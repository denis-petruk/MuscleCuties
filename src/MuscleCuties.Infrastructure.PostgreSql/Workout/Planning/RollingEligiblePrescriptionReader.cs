using System.Text.Json;
using System.Text.Json.Nodes;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>One immutable eligibility view inside the caller's tenant, account and catalog locks.</summary>
internal sealed class RollingEligiblePrescriptionReader(StrengthPlanPreviewSourceV020? snapshot,
    IReadOnlyDictionary<int, int> publicByDefinition)
{
    internal static async Task<RollingEligiblePrescriptionReader> LoadAsync(PostgresDbContext db, Guid owner,
        TimeProvider? clock, CancellationToken ct)
    {
        await PlanningCatalogFingerprint.LockCatalogAsync(db, ct).ConfigureAwait(false);
        var source = await new PostgresStrengthPlanPreviewSourceV020(db, clock)
            .LoadInCurrentTransactionAsync(owner, ct, readyPreview: true, includeRolling: false).ConfigureAwait(false);
        var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking().Where(d => d.SourceExerciseId != null)
            .Select(d => new { d.Id, Source = d.SourceExerciseId!.Value, d.Name }).ToArrayAsync(ct).ConfigureAwait(false);
        var mirrors = await db.Exercises.AsNoTracking().Where(e => e.Code.StartsWith("ENGINE_"))
            .Select(e => new { e.Id, e.Code, e.Name }).ToArrayAsync(ct).ConfigureAwait(false);
        // A linked pair must also name the same exercise, as the shared identity map requires.
        var definitionNames = definitions.ToDictionary(d => d.Id, d => d.Name);
        var publicNames = mirrors.ToDictionary(e => e.Id, e => e.Name);
        var linked = MapIdentities(definitions.Select(d => (d.Id, d.Source)), mirrors.Select(e => (e.Id, e.Code)))
            .Where(pair => definitionNames.TryGetValue(pair.Key, out var definitionName) &&
                publicNames.TryGetValue(pair.Value, out var publicName) &&
                ExerciseIdentityMap.SameName(definitionName, publicName))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        return new(source, linked);
    }

    internal static IReadOnlyDictionary<int, int> MapIdentities(IEnumerable<(int Id, int Source)> definitions,
        IEnumerable<(int Id, string Code)> mirrors)
    {
        var byCode = mirrors.ToLookup(e => e.Code, StringComparer.Ordinal);
        return definitions.GroupBy(d => d.Source).Where(g => g.Key > 0 && g.Count() == 1)
            .Select(g => (Definition: g.Single().Id, Public: byCode["ENGINE_" + g.Key.ToString(CultureInfo.InvariantCulture)].ToArray()))
            .Where(p => p.Public is [{ Id: > 0 }]).ToDictionary(p => p.Definition, p => p.Public[0].Id);
    }

    internal ReadyWorkoutDecision Select(DateOnly date, int minutes, WorkoutActivityType style, CancellationToken ct,
        IReadOnlyList<WorkoutDayExerciseRecord>? existing = null, bool chosenDate = false,
        IReadOnlySet<int>? currentExercises = null)
    {
        var source = Executable();
        // A saved workout from a past date that she opens now is checked for today.
        if (existing is not null && source?.ReadyEvidence?.Safety.AccountDate is { } today && date < today)
            (date, chosenDate) = (today, true);
        // A stored exercise that an injury restricts (or that has no reviewed mapping) is affected, and so is one her
        // current settings rule out. Only that slot may change: to an eligible exercise with the same sets, reps, time
        // and effort, or, with none, it is left out today.
        HashSet<WorkoutDayExerciseRecord> Rows(Func<WorkoutDayExerciseRecord, bool> filter) =>
            (existing ?? []).Where(filter).ToHashSet<WorkoutDayExerciseRecord>(ReferenceEqualityComparer.Instance);
        var injured = Rows(row => IsAffected(row, source));
        var affected = Rows(row => injured.Contains(row) || IsRuledOut(row, source));
        ReadyWorkoutDecision Decide(bool swap) => PreviewReadyWorkoutUseCase.DecideRollingStrength(source, date, minutes, style, ct,
            existing is null ? null : t => t with { Slots = t.Slots.Select(slot => slot with
            {
                Options = slot.Options.Where(dose => dose is not null && publicByDefinition.TryGetValue(dose.ExerciseId, out var id) &&
                    (existing.Any(row => !affected.Contains(row) && Matches(row, id, t.Floor.TemplateId, slot.Id, dose)) ||
                     swap && existing.Any(row => affected.Contains(row) && SameDose(row, t.Floor.TemplateId, slot.Id, dose) &&
                        row.ExerciseId != id))),
                MemberIds = new HashSet<int>(),
                MayStayEmpty = existing.Where(row => InSlot(row, t.Floor.TemplateId, slot.Id)).All(affected.Contains)
            }).ToArray() }, chosenDate, currentExercises is null ? null :
                publicByDefinition.Where(p => currentExercises.Contains(p.Value)).Select(p => p.Key).ToHashSet());
        ReadyWorkoutDecision? result = null;
        // A swap that does not fit (time, a repeated exercise) leaves the exercise out instead of losing the session.
        foreach (var swap in affected.Count > 0 ? new[] { true, false } : [false])
        {
            result = Checked(Decide(swap), existing, affected, injured);
            if (result.Prescription is not null || result.Outcome != ReadyWorkoutOutcome.NoFit) return result;
        }
        return result!;
    }

    private ReadyWorkoutDecision Checked(ReadyWorkoutDecision decision, IReadOnlyList<WorkoutDayExerciseRecord>? existing,
        IReadOnlySet<WorkoutDayExerciseRecord> affected, IReadOnlySet<WorkoutDayExerciseRecord> injured)
    {
        // Every exercise loads an injured area: the day stays and carries no strength movement. A day that only her
        // settings empty is not that: it has no fit here, and the caller keeps it as stored.
        if (decision.Reasons.Contains(ReadyWorkoutMinimumSearch.InjuryLightDay) ||
            existing is not null && decision.Outcome == ReadyWorkoutOutcome.NoFit && injured.Count == existing.Count)
            return existing is not null && injured.Count < existing.Count
                ? new(ReadyWorkoutOutcome.NoFit, "ViewConstraints", [RollingPlanReason.NoEligibleContent]) : new(ReadyWorkoutOutcome.Adapted, "StartSession",
                [ReadyWorkoutMinimumSearch.InjuryLightDay], decision.NextPermittedDate, new ReadyPrescription(LightDayTemplateId,
                    WorkoutActivityType.GeneralStrength, 0, 0, 0, [], ActivitySessionDurationRule.GentleRecoveryDefaultMinutes * 60m));
        if (decision.Prescription is not { } selected) return decision;
        var recipe = selected with { Movements = selected.Movements.Select(m => m with
            { Dose = m.Dose with { ExerciseId = publicByDefinition[m.Dose.ExerciseId] } }).ToArray() };
        if (existing is not null && (
            existing.Any(row => !affected.Contains(row) && recipe.Movements.Count(m => Matches(row, m.Dose.ExerciseId, recipe.TemplateId, m.SlotId, m.Dose)) != 1) ||
            recipe.Movements.Any(m => existing.Count(row => affected.Contains(row)
                ? row.ExerciseId != m.Dose.ExerciseId && SameDose(row, recipe.TemplateId, m.SlotId, m.Dose)
                : Matches(row, m.Dose.ExerciseId, recipe.TemplateId, m.SlotId, m.Dose)) < 1) ||
            recipe.Movements.Count > existing.Count))
            return new(ReadyWorkoutOutcome.NoFit, "ViewConstraints", [RollingPlanReason.NoEligibleContent]);
        return decision with { Prescription = recipe };
    }

    /// <summary>The template id of a day whose every exercise loads an injured area.</summary>
    internal const string LightDayTemplateId = "INJURY-LIGHT-DAY";

    /// <summary>True when a stored row cannot be kept as it is: an injury restricts its exercise, or the catalog has no
    /// reviewed mapping for it. The facts are the ones the eligibility rule itself reads. With no injury, nothing is.</summary>
    private bool IsAffected(WorkoutDayExerciseRecord row, StrengthPlanPreviewSourceV020? source)
    {
        if (source is null) return false;
        var pain = source.PainRestrictions.Where(p => !p.IsResolved).ToArray();
        var sites = pain.Aggregate(source.ActiveInjuryFlags, (all, item) => all | item.SiteFlag) |
            (source.ReadyEvidence is { } evidence
                ? ReadyWorkoutEligibility.RestrictedSites(evidence.Injuries, evidence.Safety.AccountDate) : InjuryFlag.None);
        var patterns = (source.BlockedMovementPatterns ?? new HashSet<MovementPattern>())
            .Concat(pain.Where(item => item.BlockedPattern.HasValue).Select(item => item.BlockedPattern!.Value)).ToHashSet();
        var definition = publicByDefinition.FirstOrDefault(pair => pair.Value == row.ExerciseId).Key;
        if (definition != 0 && pain.Any(item => item.ExerciseId == definition)) return true;
        // An exercise whose review changed is unavailable on its own; the rest of the day goes on.
        if (definition != 0 && source.ReadyEvidence is { } reviews && !reviews.ReviewedExerciseConditions.ContainsKey(definition))
            return true;
        if (sites == InjuryFlag.None && patterns.Count == 0) return false;
        var candidate = source.Catalog.Select(entry => entry.Candidate)
            .FirstOrDefault(c => definition != 0 && c.ExerciseId == definition);
        return candidate is null || candidate.Contraindications is null ||
            (candidate.Contraindications & sites) != InjuryFlag.None || patterns.Contains(candidate.Pattern);
    }

    /// <summary>True when neither an injury nor her settings keep the stored exercise out of the day.</summary>
    internal bool IsAvailable(WorkoutDayExerciseRecord row) =>
        Executable() is { } source && !IsAffected(row, source) && !IsRuledOut(row, source);

    /// <summary>True when her current equipment or exclusions rule the stored exercise out.</summary>
    private bool IsRuledOut(WorkoutDayExerciseRecord row, StrengthPlanPreviewSourceV020? source)
    {
        var definition = publicByDefinition.FirstOrDefault(pair => pair.Value == row.ExerciseId).Key;
        if (source is null || definition == 0) return false;
        return PlanningSafetyInputs.RuledOutBySettings(definition,
            source.Catalog.Select(entry => entry.Candidate).FirstOrDefault(c => c.ExerciseId == definition)?.RequiredEquipment,
            source.ExcludedExerciseIds ?? new HashSet<int>(), source.EquipmentAnswerMissing ? null
                : StrengthPlanPreviewRule.AvailableEquipmentFor(source.Equipment, source.SavedAnswers?.EquipmentCapabilities));
    }

    private static bool InSlot(WorkoutDayExerciseRecord row, string template, string slot) =>
        (row.PlanningTemplateId is null or "ROLLING-PLAN" || row.PlanningTemplateId == template) &&
        (row.PlanningTemplateVersion is null || row.PlanningTemplateVersion == StrengthTemplateCatalog.Version) &&
        (row.PlanningSlotId is null || row.PlanningSlotId == slot);

    /// <summary>The stored numbers of a row match a dose: same slot, sets, reps, time and effort, any exercise.</summary>
    private static bool SameDose(WorkoutDayExerciseRecord row, string template, string slot, ReadyDose dose) =>
        InSlot(row, template, slot) && !row.IsOptional && row.OptionalSets == 0 &&
        row.Sets == dose.WorkingSets && row.Reps == (dose.RepsMin ?? 0) && row.DurationSeconds == dose.WorkSeconds &&
        row.TargetRepetitionsInReserve == dose.TargetRir;

    /// <summary>The movements that stand in for a stored row of the same slot, by row id.</summary>
    internal static IReadOnlyDictionary<Guid, ReadyMovement> Swaps(ReadyPrescription recipe,
        IReadOnlyList<WorkoutDayExerciseRecord> existing)
    {
        var kept = existing.Where(row => recipe.Movements.Any(m =>
            Matches(row, m.Dose.ExerciseId, recipe.TemplateId, m.SlotId, m.Dose))).Select(row => row.Id).ToHashSet();
        var swaps = new Dictionary<Guid, ReadyMovement>();
        foreach (var move in recipe.Movements.Where(m => !existing.Any(row =>
            Matches(row, m.Dose.ExerciseId, recipe.TemplateId, m.SlotId, m.Dose))))
            if (existing.FirstOrDefault(row => !kept.Contains(row.Id) && !swaps.ContainsKey(row.Id) &&
                SameDose(row, recipe.TemplateId, move.SlotId, move.Dose)) is { } replaced)
                swaps.Add(replaced.Id, move);
        return swaps;
    }

    /// <summary>The checked changes that would give a new account its first plan.</summary>
    internal RollingPlanSetupDto? AdviseFirstSetup(DateOnly date, int minutes, WorkoutActivityType style,
        IEnumerable<DayOfWeek> weekdays, CancellationToken ct) =>
        Executable() is { } source ? RollingFirstSetupAdvisor.Advise(source, date, minutes, style, weekdays, ct) : null;

    // Without a unique public mirror a reviewed definition cannot become an executable row.
    private StrengthPlanPreviewSourceV020? Executable() => snapshot is null ? null : snapshot with
    { Catalog = snapshot.Catalog.Where(e => publicByDefinition.ContainsKey(e.Candidate.ExerciseId)).ToArray() };

    private static bool Matches(WorkoutDayExerciseRecord row, int publicId, string template, string slot, ReadyDose dose) =>
        row.ExerciseId == publicId && SameDose(row, template, slot, dose);

    internal static Task<bool> IsRollingAsync(PostgresDbContext db, Guid owner, Guid plan, Guid day,
        IReadOnlyList<WorkoutDayExerciseRecord> rows, CancellationToken ct)
    {
        if (rows.Any(r => r.PlanningTemplateId == "ROLLING-PLAN")) return Task.FromResult(true);
        // Only a rolling creation record for this day establishes ownership of its strength dose.
        // A Keep snapshot on an ordinary accepted plan does not transfer that authority.
        var marker = JsonSerializer.Serialize(new { occurrences = new[] { new { occurrenceId = day,
            action = (int)RollingOccurrenceAction.Create } } }, JsonSerializerOptions.Web);
        return db.WorkoutPlanSnapshots.AsNoTracking().AnyAsync(s => s.UserId == owner && s.PlanId == plan &&
            EF.Functions.JsonContains(s.DecisionJson!, marker), ct);
    }

    internal static async Task<bool> StoredDoseMatchesAsync(PostgresDbContext db, Guid owner, Guid plan, Guid day,
        ReadyPrescription current, CancellationToken ct)
    {
        // A light day replaces no stored dose, so there is nothing to compare.
        if (current.TemplateId == LightDayTemplateId) return true;
        var key = day.ToString("D");
        var marker = JsonSerializer.Serialize(new { reviewedStrength = new Dictionary<string, object> { [key] = new { } } });
        var json = await db.WorkoutPlanSnapshots.AsNoTracking().Where(s => s.UserId == owner && s.PlanId == plan &&
            EF.Functions.JsonContains(s.DecisionJson!, marker)).Select(s => s.DecisionJson).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        // Pre-existing rolling plans have no sidecar. Their entire set of actual rows has already
        // been checked against today's eligible slots and their prescribed dose.
        if (json is null) return true;
        using var doc = JsonDocument.Parse(json);
        var prior = doc.RootElement.GetProperty("reviewedStrength").GetProperty(key);
        // The order of the movements is presentation: a plan stored in another order is the same dose.
        var order = prior.GetProperty("movements").EnumerateArray().Select(m => m.GetProperty("slotId").GetString()).ToList();
        var now = JsonSerializer.SerializeToElement(current with
            { Movements = current.Movements.OrderBy(m => order.IndexOf(m.SlotId)).ToArray() }, JsonSerializerOptions.Web);
        return DoseMatches(prior, now);
    }

    /// <summary>
    ///     Compares the stored dose with the current one. The suggested load follows what she logs, so it never makes a
    ///     stored day invalid. A movement whose exercise differs from the stored one is a confirmed swap of that slot:
    ///     what belongs to the exercise itself (its id, sides, tempo, setup and time) is left out for that movement only.
    ///     Sets, repetitions, effort and rest stay strictly compared, and so does every unswapped movement. A stored
    ///     movement missing now was left out for an injury: the selection above already proved every other row is present.
    /// </summary>
    internal static bool DoseMatches(JsonElement prior, JsonElement now)
    {
        var stored = JsonNode.Parse(prior.GetRawText())!.AsObject();
        var current = JsonNode.Parse(now.GetRawText())!.AsObject();
        var storedMoves = stored["movements"]!.AsArray();
        var currentMoves = current["movements"]!.AsArray();
        var present = currentMoves.Select(move => move!["slotId"]?.GetValue<string>()).ToHashSet();
        var swapped = false;
        foreach (var leftOut in storedMoves.Where(move => !present.Contains(move!["slotId"]?.GetValue<string>())).ToArray())
        {
            storedMoves.Remove(leftOut);
            swapped = true;
        }
        if (storedMoves.Count != currentMoves.Count) return false;
        for (var i = 0; i < storedMoves.Count; i++)
        {
            var storedMove = storedMoves[i]!.AsObject();
            var currentMove = currentMoves[i]!.AsObject();
            if (storedMove["slotId"]?.GetValue<string>() != currentMove["slotId"]?.GetValue<string>()) return false;
            foreach (var move in new[] { storedMove, currentMove })
            {
                move["dose"]!.AsObject().Remove("loadKg");
                move["dose"]!.AsObject().Remove("loadMode");
            }
            if (storedMove["dose"]!["exerciseId"]!.GetValue<int>() == currentMove["dose"]!["exerciseId"]!.GetValue<int>()) continue;
            swapped = true;
            foreach (var moved in new[] { storedMove, currentMove })
            {
                moved.Remove("sides");
                moved.Remove("setupMinutes");
                moved.Remove("totalSeconds");
                moved["dose"]!.AsObject().Remove("exerciseId");
                moved["dose"]!.AsObject().Remove("secondsPerRep");
            }
        }
        if (swapped)
        {
            // The session length is the sum of its movements. The selection above already kept it within her minutes.
            stored.Remove("totalSeconds");
            current.Remove("totalSeconds");
        }
        return JsonNode.DeepEquals(stored, current);
    }

    /// <summary>Rows are read back by id, so the ids carry the order of the session.</summary>
    internal static IEnumerable<WorkoutDayExerciseRecord> Rows(ReadyPrescription recipe, Guid owner, Guid day) =>
        recipe.Movements.Select((m, i) => new WorkoutDayExerciseRecord
        {
            Id = Guid.CreateVersion7(DateTimeOffset.UtcNow.AddSeconds(i)), UserId = owner, WorkoutDayId = day, ExerciseId = m.Dose.ExerciseId,
            PlanningTemplateId = recipe.TemplateId, PlanningTemplateVersion = StrengthTemplateCatalog.Version,
            PlanningSlotId = m.SlotId, Sets = m.Dose.WorkingSets, Reps = m.Dose.RepsMin ?? 0,
            TargetRepetitionsInReserve = m.Dose.TargetRir, DurationSeconds = m.Dose.WorkSeconds
        });

    /// <summary>The stored rows with the current dose details. A row the recipe swaps or leaves out keeps its stored form
    /// here, so the readiness and occurrence rules still see the plan as saved; the start then applies the injuries.</summary>
    internal static IReadOnlyList<PlannedExerciseSnapshot> Freeze(ReadyPrescription recipe,
        IReadOnlyList<WorkoutDayExerciseRecord> existing) =>
        [.. recipe.Movements.Select(m => (Move: m, Row: existing.SingleOrDefault(r =>
                Matches(r, m.Dose.ExerciseId, recipe.TemplateId, m.SlotId, m.Dose))))
            .Where(item => item.Row is not null).Select(item => WithDose(PlannedExerciseSnapshot.FromRecord(item.Row!), item.Move)),
         .. existing.Where(row => !recipe.Movements.Any(m =>
                Matches(row, m.Dose.ExerciseId, recipe.TemplateId, m.SlotId, m.Dose))).Select(PlannedExerciseSnapshot.FromRecord)];

    /// <summary>One frozen exercise with everything the recipe knows about its dose.</summary>
    internal static PlannedExerciseSnapshot WithDose(PlannedExerciseSnapshot row, ReadyMovement m) => row with
    {
        ExerciseId = m.Dose.ExerciseId,
        MinRepetitions = m.Dose.RepsMin ?? 0, MaxRepetitions = m.Dose.RepsMax ?? 0,
        WarmUpSets = m.Dose.WarmupSets, RestSeconds = m.Dose.RestSeconds, IsUnilateral = m.Sides == 2,
        LoadStatus = m.Dose.LoadMode.ToString(), PrescribedLoadKg = m.Dose.LoadKg
    };
}

/// <summary>
/// The resolve recheck for one rolling day, loaded once for a swap or a candidate list. It runs the same reader,
/// strategy and stored-dose rule as the resolve recheck, so a swap is offered and accepted only when the day still passes.
/// </summary>
internal sealed class RollingDayCheck
{
    private readonly PostgresDbContext db;
    private readonly Guid owner;
    private readonly Guid plan;
    private readonly Guid day;
    private readonly DateOnly date;
    private readonly RollingEligiblePrescriptionReader? reader;
    private readonly int minutes;
    private readonly WorkoutActivityType style;
    private readonly bool chosenDate;

    private RollingDayCheck(PostgresDbContext db, Guid owner, Guid plan, Guid day, DateOnly date,
        RollingEligiblePrescriptionReader? reader, int minutes, WorkoutActivityType style, bool chosenDate)
    {
        this.db = db;
        this.owner = owner;
        this.plan = plan;
        this.day = day;
        this.date = date;
        this.reader = reader;
        this.minutes = minutes;
        this.style = style;
        this.chosenDate = chosenDate;
    }

    /// <summary>Null when the day is not a rolling day. A rolling day whose strategy cannot be read keeps no swap.</summary>
    internal static async Task<RollingDayCheck?> LoadAsync(PostgresDbContext db, Guid owner, Guid plan, Guid day,
        DateOnly date, IReadOnlyList<WorkoutDayExerciseRecord> rows, TimeProvider? clock, CancellationToken ct)
    {
        if (!await RollingEligiblePrescriptionReader.IsRollingAsync(db, owner, plan, day, rows, ct).ConfigureAwait(false))
            return null;
        var snapshot = await new PostgresRollingPlanSource(db, clock)
            .LoadInCurrentTransactionAsync(owner, ct).ConfigureAwait(false);
        if (snapshot is null || !Enum.TryParse<WorkoutActivityType>(snapshot.Strategy.StrengthStyle, true, out var style) ||
            !StrengthStyleSelectionRule.IsStrengthStyle(style))
            return new(db, owner, plan, day, date, null, 0, WorkoutActivityType.GeneralStrength, false);
        var reader = await RollingEligiblePrescriptionReader.LoadAsync(db, owner, clock, ct)
            .ConfigureAwait(false);
        // A workout she moved is checked on the date she chose, even when that is not one of her usual days.
        return new(db, owner, plan, day, date, reader, snapshot.Strategy.SessionMinutes, style,
            snapshot.Occurrences.Any(o => o.OccurrenceId == day && o.AdjustmentId.HasValue));
    }

    /// <summary>True when the day, with these rows, still has a prescription whose stored dose matches.</summary>
    internal async Task<bool> KeepsAsync(IReadOnlyList<WorkoutDayExerciseRecord> rows, CancellationToken ct)
    {
        if (reader is null) return false;
        var selected = reader.Select(date, minutes, style, ct, rows, chosenDate);
        if (selected.Prescription is null) return false;
        return await RollingEligiblePrescriptionReader.StoredDoseMatchesAsync(db, owner, plan, day,
            selected.Prescription, ct).ConfigureAwait(false);
    }

    /// <summary>Checks the day with one row holding another public exercise, and restores the row afterwards.</summary>
    internal async Task<bool> KeepsWithAsync(IReadOnlyList<WorkoutDayExerciseRecord> rows, Guid rowId, int publicId,
        CancellationToken ct)
    {
        var row = rows.Single(item => item.Id == rowId);
        var original = row.ExerciseId;
        row.ExerciseId = publicId;
        // An exercise that would itself be left out of the day is no swap for it.
        try { return reader?.IsAvailable(row) == true && await KeepsAsync(rows, ct).ConfigureAwait(false); }
        finally { row.ExerciseId = original; }
    }
}
