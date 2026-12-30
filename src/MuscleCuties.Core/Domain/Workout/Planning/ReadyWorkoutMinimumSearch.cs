using MuscleCuties.Core.Domain.Workout.Planning.V2;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyWorkoutOutcome;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>Finds a witnessed minimum in the finite set of reviewed prescriptions. Quotas never decide feasibility.</summary>
public static class ReadyWorkoutMinimumSearch
{
    /// <summary>Every exercise of the session loads an injured area. The day still opens, with light activity instead.</summary>
    public const string InjuryLightDay = "InjuryLightDay";

    public static ReadyWorkoutDecision Decide(ReadyInputResult resolution, ReadyWorkoutEvidence evidence,
        IReadOnlyList<StrengthExerciseCatalogEntry> catalog, IEnumerable<ReadyTemplate> templates,
        int optimizationQuota = 0, CancellationToken cancellationToken = default, CancellationToken stopOptimizing = default,
        ReadySessionPreference? preference = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (resolution.Failure is { } f)
            return f.Kind switch
            {
                ReadyFailureKind.NoFit => new(NoFit, "ViewConstraints", [f.Reason]),
                ReadyFailureKind.InvalidData => new(InvalidData, "ReviewInvalidData", [f.Reason]),
                ReadyFailureKind.UnknownSafety => new(UnknownSafety, "ReviewSafety", [f.Reason]),
                ReadyFailureKind.StaleSafety => new(StaleSafety, "RevalidateSafety", [f.Reason]),
                ReadyFailureKind.HardStop => new(HardStop, "SafetyHold", [f.Reason]),
                _ => Failed()
            };
        if (resolution.Inputs is not { } input || optimizationQuota < 0) return Failed();
        try
        {
            var eligibility = ReadyWorkoutEligibility.Filter(catalog, input, evidence);
            var allowed = eligibility.EligibleCandidates.ToDictionary(e => e.ExerciseId);
            var reasons = new SortedSet<string>(StringComparer.Ordinal);
            ReadyTemplateProof? best = null;
            var proofs = new Dictionary<string, ReadyTemplateProof>(StringComparer.Ordinal);
            var emptied = InjuryBlockedIds(eligibility);
            var lightDay = false;
            var candidates = templates.ToArray();
            // A complete session always wins. Only when none exists are the slots an injury emptied left out.
            foreach (var leaveOutInjured in new[] { false, true })
            {
                if (leaveOutInjured && (best is not null || emptied.Count == 0 &&
                    !candidates.Any(t => t.Slots.Any(slot => slot.MayStayEmpty)))) break;
                foreach (var group in candidates.GroupBy(t => (t.Floor.TemplateId, t.Activity, t.VariantId))
                    .OrderBy(g => g.Key.TemplateId, StringComparer.Ordinal).ThenBy(g => g.Key.Activity).ThenBy(g => g.Key.VariantId, StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var t = group.First();
                    if (!input.Activities.Value.Contains(t.Activity)) continue;
                    if (!input.MaximumMinutes.TryGetValue(t.Activity, out var minutes)) return Failed();
                    var cap = minutes is null ? decimal.MaxValue : minutes.Value * 60m;
                    if (group.Count() != 1 || !TrustedTemplate(t,evidence))
                    { reasons.Add("TemplateEvidenceMissing"); continue; }
                    var slots = t.Slots.OrderBy(s => s.Id, StringComparer.Ordinal).ToArray();
                    var options = slots.Select(slot => Options(slot, allowed)).ToArray();
                    if (leaveOutInjured)
                    {
                        if (LeaveOutInjured(t, slots, options, emptied) is not { } reduced) continue;
                        if (options.All(slot => slot.Length == 0)) { lightDay = true; continue; }
                        t = reduced;
                    }
                    var floor = t.Floor;
                    var overhead = t.PreparationSeconds!.Value + t.CooldownSeconds!.Value + t.FinisherSeconds!.Value;
                    var chosen = new List<ReadyMovement>();
                    var used = new HashSet<int>();
                    ReadyPrescription? minimum = null;
                    // Two partial paths are equivalent if they face the same remaining slots, unmet counts and
                    // reusable ids and preference misses. A longer preferred prefix cannot dominate a shorter fallback
                    // under a hard time cap. For equal misses keep the shortest; on ties keep the first stable path.
                    var futureIds = Enumerable.Range(0, slots.Length).Select(i =>
                        options.Skip(i).SelectMany(s => s).Select(m => m.Dose.ExerciseId).ToHashSet()).ToArray();
                    var muscles = t.DirectSetCeiling.HasValue ? options.SelectMany(s => s)
                        .Select(m => t.PrimaryMuscles!.GetValueOrDefault(m.Dose.ExerciseId))
                        .OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() : [];
                    var visited = new Dictionary<(int Slot, int Exercises, long Sets, string Used, string MuscleCounts, int PreferenceMisses),decimal>();
                    // The order of this traversal is the deterministic tie-break (slot, exercise, dose, omission last).
                    // Preference misses and duration are both additive/nonnegative; a cheaper fallback cannot prune a preferred witness.
                    void Visit(int index, decimal seconds, long sets, int limited)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (sets > t.MaximumWorkingSets || chosen.Count > t.MaximumExercises || !WithinMuscleCeiling(t, chosen)) return;
                        if (seconds > cap) { reasons.Add("TimeCapExceeded"); return; }
                        if ((minimum is not null && (limited,seconds).CompareTo(Rank(minimum)) >= 0) ||
                            chosen.Count + slots.Length - index < floor.MinimumExercises) return;
                        if (index == slots.Length)
                        {
                            if (chosen.Count >= floor.MinimumExercises && sets >= floor.MinimumWorkingSets)
                                minimum = Make(t, chosen, seconds);
                            return;
                        }
                        var key = (index, t.MaximumExercises.HasValue ? chosen.Count : Math.Max(0,floor.MinimumExercises-chosen.Count),
                            t.MaximumWorkingSets.HasValue ? sets : Math.Max(0L,floor.MinimumWorkingSets-sets), string.Join(',',used.Where(futureIds[index].Contains).Order()),
                            string.Join(',',muscles.Select(g => chosen.Where(m => t.PrimaryMuscles![m.Dose.ExerciseId] == g).Sum(m => (long)m.Dose.WorkingSets))), limited);
                        if (visited.TryGetValue(key,out var previous) && previous <= seconds) return;
                        visited[key] = seconds;
                        var required = floor.MinimumSetsBySlotId.GetValueOrDefault(slots[index].Id);
                        foreach (var move in options[index])
                        {
                            if (move.Dose.WorkingSets < required || !used.Add(move.Dose.ExerciseId)) continue;
                            chosen.Add(move);
                            Visit(index + 1, seconds + move.TotalSeconds, sets + move.Dose.WorkingSets, limited + (move.Dose.GoalFallback ? 1 : 0));
                            chosen.RemoveAt(chosen.Count - 1);
                            used.Remove(move.Dose.ExerciseId);
                        }
                        if (required == 0) Visit(index + 1, seconds, sets, limited);
                    }
                    Visit(0, overhead, 0, 0);
                    if (minimum is null) reasons.Add("NoReviewedDoseCombinationWithinConstraints");
                    if (minimum is null) continue;
                    var proven = new ReadyTemplateProof(t, options, minimum, cap);
                    proofs.TryAdd(t.Floor.TemplateId, proven);
                    // A reviewed floor wins over a template that claims none, however short that one is.
                    if (best is null || (Claimless(t), Rank(minimum)).CompareTo((Claimless(best.Template), Rank(best.Minimum))) < 0)
                        best = proven;
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (best is null && lightDay) return new(NoFit, "ViewConstraints", [InjuryLightDay]);
            if (best is not { } proof)
            {
                foreach (var reason in eligibility.Decisions.Where(d => d.Status != ExerciseEligibilityStatus.Eligible)
                    .SelectMany(d => d.Reasons)) reasons.Add(reason.ToString());
                reasons.Add(allowed.Count == 0 ? "NoEligibleExercise" : "NoReviewedPrescriptionFits");
                return new(NoFit, "ViewConstraints", reasons.ToArray());
            }

            reasons.Clear();
            var result = proof.Minimum;
            if (preference is not null)
                (proof, result) = ReadySessionComposer.Compose(proof, proofs, allowed, preference, cancellationToken);
            // Improve movement coverage only with a known cap. Never replace a selected movement, change its
            // load, or treat an interrupted optimization as completed feasibility.
            if (input.MaximumMinutes[result.Activity].HasValue && optimizationQuota > 0)
            {
                var richer = result.Movements.ToList();
                var seconds = result.TotalSeconds;
                foreach (var slot in proof.Options)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (stopOptimizing.IsCancellationRequested || optimizationQuota == 0) break;
                    foreach (var move in slot)
                    {
                        if (optimizationQuota == 0 || stopOptimizing.IsCancellationRequested) break;
                        optimizationQuota--;
                        if (move.Dose.GoalFallback || richer.Any(m => m.SlotId == move.SlotId || m.Dose.ExerciseId == move.Dose.ExerciseId) ||
                            richer.Count + 1 > proof.Template.MaximumExercises ||
                            richer.Sum(m => (long)m.Dose.WorkingSets) + move.Dose.WorkingSets > proof.Template.MaximumWorkingSets ||
                            seconds + move.TotalSeconds > proof.Cap || !WithinMuscleCeiling(proof.Template, richer.Append(move))) continue;
                        richer.Add(move);
                        seconds += move.TotalSeconds;
                        break;
                    }
                }
                if (!stopOptimizing.IsCancellationRequested) result = Make(proof.Template, richer, seconds);
                else reasons.Add("OptimizationInterrupted");
            }
            if (!IsWitness(result, proof.Template, proof.Options, proof.Cap)) return Failed();
            if (input.Activities.Origin == ReadyOrigin.Default || input.Goal.Origin == ReadyOrigin.Default ||
                input.Equipment.Origin == ReadyOrigin.Default) reasons.Add("DefaultsApplied");
            if (Rank(result).Limited != 0) reasons.Add("GoalPriorityLimited");
            if (proof.Template.Slots.Count > result.Movements.Count) reasons.Add("PartialMovementCoverage");
            cancellationToken.ThrowIfCancellationRequested();
            return new(reasons.Count == 0 ? Ready : Adapted, input.Schedule switch {
                ReadySchedule.Today => "StartSession", ReadySchedule.Future => "ViewNextDate", _ => "ViewSequence"
            }, reasons.ToArray(), input.NextPermittedDate, result);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !cancellationToken.IsCancellationRequested)
        {
            return Failed(); // incomplete traversal is not a negative proof; do not leak inputs or exceptions
        }
    }

    internal static (int Limited, decimal Seconds) Rank(ReadyPrescription p) =>
        (p.Movements.Count(m => m.Dose.GoalFallback), p.TotalSeconds);

    internal static bool Claimless(ReadyTemplate t) => TemplateVolumeFloorRule.IsNoClaim(t.Floor);

    private static ReadyWorkoutDecision Failed() => new(SearchFailure,"Retry",["MinimumSearchIncomplete"]);

    internal static bool TrustedTemplate(ReadyTemplate t, ReadyWorkoutEvidence evidence) =>
        t.MaximumExercises is not < 0 && t.MaximumWorkingSets is not < 0 &&
        (t.DirectSetCeiling is null || t.DirectSetCeiling > 0 && t.PrimaryMuscles is not null) &&
        !string.IsNullOrWhiteSpace(t.VariantId) &&
        (TemplateVolumeFloorRule.IsNoClaim(t.Floor) || evidence.ProvenFloorTemplateIds.Contains(t.Floor.TemplateId) &&
        TemplateVolumeFloorRule.GetReviewedFloor(t.Floor.TemplateId,
            new Dictionary<string,TemplateVolumeFloor>{{t.Floor.TemplateId,t.Floor}}) is not null) &&
        t.PreparationSeconds is >= 0 && t.CooldownSeconds is >= 0 && t.FinisherSeconds is >= 0 &&
        t.Slots.All(s => !string.IsNullOrWhiteSpace(s.Id)) &&
        t.Slots.DistinctBy(s => s.Id).Count() == t.Slots.Count &&
        t.Floor.MinimumSetsBySlotId.All(p => p.Value == 0 || t.Slots.Any(s => s.Id == p.Key));

    /// <summary>The exercises an injury (or another explicit restriction) keeps out.</summary>
    internal static IReadOnlySet<int> InjuryBlockedIds(ExerciseSelectionResult eligibility) =>
        eligibility.Decisions.Where(d => d.Candidate is not null &&
                d.Reasons.Contains(ExerciseEligibilityReason.ExplicitRestrictionConflict))
            .Select(d => d.Candidate!.ExerciseId).ToHashSet();

    /// <summary>The template without the slots an injury left with no safe exercise, or null when no slot was emptied that
    /// way. Only those slots lose their minimum, so an injury removes exercises and never the session.</summary>
    internal static ReadyTemplate? LeaveOutInjured(ReadyTemplate t, IReadOnlyList<ReadySlot> slots, ReadyMovement[][] options,
        IReadOnlySet<int> blocked)
    {
        var empty = slots.Where((slot, i) => options[i].Length == 0 &&
                (slot.MayStayEmpty || slot.MemberIds.Overlaps(blocked)))
            .Select(slot => slot.Id).ToHashSet(StringComparer.Ordinal);
        if (empty.Count == 0) return null;
        var minimums = t.Floor.MinimumSetsBySlotId.ToDictionary(p => p.Key, p => empty.Contains(p.Key) ? 0 : p.Value,
            StringComparer.Ordinal);
        return t with
        {
            Floor = t.Floor with
            {
                MinimumSetsBySlotId = minimums,
                MinimumExercises = Math.Max(1, minimums.Values.Count(sets => sets > 0)),
                MinimumWorkingSets = Math.Max(1, minimums.Values.Sum())
            }
        };
    }

    internal static ReadyMovement[] Options(ReadySlot slot, Dictionary<int,ReviewedExerciseCandidate> eligible) =>
        slot.Options.OfType<ReadyDose>().Distinct().GroupBy(d => (d.ExerciseId,d.DoseId))
            .Where(g => g.Count() == 1 && eligible.ContainsKey(g.Key.ExerciseId))
            .Select(g => Movement(slot.Id,g.First(),eligible[g.Key.ExerciseId])).OfType<ReadyMovement>()
            .OrderBy(m => m.Dose.ExerciseId).ThenBy(m => m.Dose.DoseId,StringComparer.Ordinal).ToArray();

    private static ReadyMovement? Movement(string slot, ReadyDose d, ReviewedExerciseCandidate row)
    {
        if (string.IsNullOrWhiteSpace(d.DoseId) || d.WorkingSets <= 0 || d.RestSeconds < 0 ||
            d.WarmupSets < 0 || d.WarmupSetSeconds is < 0 || (d.WarmupSets > 0 && d.WarmupSetSeconds is not > 0) ||
            row.SetupMinutes is not >= 0 || d.TargetRir is < 0 || !Enum.IsDefined(d.LoadMode) ||
            row.SupportedTimingMethods?.Contains(d.TimingMethod) != true) return null;
        var validLoad = d.LoadMode switch
        {
            SessionLoadStatusV2.BodyweightZeroAddedLoad => d.LoadKg == 0 && row.RequiredEquipment is {Count: > 0} gear && gear.All(x => x is ExerciseEquipmentKind.Bodyweight or ExerciseEquipmentKind.Sliders),
            SessionLoadStatusV2.CalibrationRequired => d.LoadKg is null,
            _ => d.LoadKg is > 0
        };
        if (!validLoad) return null;
        decimal workPerSet = d.TimingMethod switch {
            ExerciseTimingMethod.StraightSets or ExerciseTimingMethod.Rounds when d.RepsMin is > 0 && d.RepsMax >= d.RepsMin && d.SecondsPerRep is > 0 &&
                d.TargetRir.HasValue && d.WorkSeconds is null => (decimal)d.RepsMax!.Value * d.SecondsPerRep.Value,
            ExerciseTimingMethod.Timed or ExerciseTimingMethod.Rounds when d.WorkSeconds is > 0 && d.SecondsPerRep is null &&
                d.RepsMin is null && d.RepsMax is null => d.WorkSeconds.Value,
            _ => 0
        };
        if (workPerSet <= 0) return null;
        int sides = row.UnilateralDoublesTime ? 2 : 1;
        var seconds = WorkoutTimingEstimatorV2.EstimateReadyMovementSeconds(
            row.SetupMinutes.Value, d.WarmupSetSeconds ?? 0m, d.WarmupSets, d.WorkingSets,
            workPerSet, sides, d.RestSeconds);
        return new(slot,d,row.SetupMinutes.Value,sides,seconds);
    }

    internal static ReadyPrescription Make(ReadyTemplate template, List<ReadyMovement> moves, decimal seconds) =>
        new(template.Floor.TemplateId,template.Activity,template.PreparationSeconds!.Value,
            template.CooldownSeconds!.Value,template.FinisherSeconds!.Value,
            moves.OrderBy(m => m.SlotId,StringComparer.Ordinal).ToArray(),seconds);

    internal static bool WithinMuscleCeiling(ReadyTemplate template, IEnumerable<ReadyMovement> movements) =>
        template.DirectSetCeiling is not { } ceiling || movements
            .GroupBy(m => template.PrimaryMuscles!.GetValueOrDefault(m.Dose.ExerciseId), StringComparer.Ordinal)
            .All(group => !string.IsNullOrWhiteSpace(group.Key) && group.Sum(m => (long)m.Dose.WorkingSets) <= ceiling);

    internal static bool IsWitness(ReadyPrescription r, ReadyTemplate t, ReadyMovement[][] options, decimal cap)
    {
        var m = r.Movements;
        return m.Count > 0 && m.Count >= t.Floor.MinimumExercises && WithinMuscleCeiling(t,m) &&
            !(m.Count > t.MaximumExercises || m.Sum(x => (long)x.Dose.WorkingSets) > t.MaximumWorkingSets) &&
            m.DistinctBy(x => x.Dose.ExerciseId).Count() == m.Count && m.DistinctBy(x => x.SlotId).Count() == m.Count &&
            m.All(x => options.Any(slot => slot.Contains(x))) &&
            m.Sum(x => (long)x.Dose.WorkingSets) >= t.Floor.MinimumWorkingSets &&
            t.Floor.MinimumSetsBySlotId.All(p => m.Where(x => x.SlotId == p.Key).Sum(x => (long)x.Dose.WorkingSets) >= p.Value) &&
            r.TotalSeconds == r.PreparationSeconds + r.CooldownSeconds + r.FinisherSeconds + m.Sum(x => x.TotalSeconds) &&
            r.TotalSeconds <= cap;
    }
}
