using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyWorkoutMinimumSearch;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyWorkoutOutcome;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>Exact feasibility for an undated two-day strength request. An incomplete proof never returns a workout.</summary>
public static class ReadyWorkoutWeeklySearch
{
    public const int MaxRawOptionRows = 1024;
    internal const int MaxPairs = 16, MaxSlots = 16, MaxRecords = 8192, MaxAttempts = 131072;
    private sealed class Bound : Exception;
    // All variants and the fallback share this one meter. Counts are cumulative, including retired layers.
    internal sealed class Work(int maxRecords = MaxRecords, int maxAttempts = MaxAttempts)
    {
        public int Rows { get; private set; }
        public int Records { get; private set; }
        public int Attempts { get; private set; }
        internal void Row() { if (Rows >= MaxRawOptionRows) throw new Bound(); Rows++; }
        internal void Retain() { if (Records >= Math.Min(maxRecords, MaxRecords)) throw new Bound(); Records++; }
        internal void Attempt() { if (Attempts >= Math.Min(maxAttempts, MaxAttempts)) throw new Bound(); Attempts++; }
    }

    /// <summary>A template with no reviewed floor asks for one set in each required slot, so nothing is proven by comparing
    /// every combination: the quickest exercise per slot is the answer, in its goal dose and its shortest dose. Searching all
    /// of them ran out of the work bound on the real catalog. Slots that cannot be told apart this way keep every choice.</summary>
    private static ReadyMovement[][] Quickest(ReadyTemplate t, ReadyMovement[][] options)
    {
        var used = new HashSet<int>();
        var result = options.Select(_ => Array.Empty<ReadyMovement>()).ToArray();
        foreach (var i in Enumerable.Range(0, options.Length)
            .Where(i => t.Floor.MinimumSetsBySlotId.GetValueOrDefault(t.Slots[i].Id) > 0)
            .OrderBy(i => options[i].Select(m => m.Dose.ExerciseId).Distinct().Count()).ThenBy(i => i))
        {
            var free = options[i].Where(m => !used.Contains(m.Dose.ExerciseId))
                .OrderBy(m => m.Dose.GoalFallback).ThenBy(m => m.TotalSeconds).ThenBy(m => m.Dose.ExerciseId).ToArray();
            if (free.Length == 0) return options;
            var id = free[0].Dose.ExerciseId;
            used.Add(id);
            result[i] = [free[0], .. free.Where(m => m.Dose.ExerciseId == id && m != free[0])
                .OrderBy(m => m.TotalSeconds).Take(1)];
        }
        return result;
    }

    private sealed record Variant(ReadyTemplate Template, ReadyMovement[][] Choices, HashSet<int>[] Remaining)
    {
        internal decimal Overhead => Template.PreparationSeconds!.Value + Template.CooldownSeconds!.Value + Template.FinisherSeconds!.Value;
    }
    // The paths contain at most MaxSlots moves combined; expired identities are kept for reconstructing
    // the winner only and are not part of the conflict key. No list of completed daily witnesses is joined.
    private sealed record Path(ReadyMovement[] First, ReadyMovement[] Day, decimal Finished, decimal Seconds, int Limited = 0);
    private sealed record Key(int Count, long DaySets, string Used, string Local, long WeekSets,
        string Weekly, bool Unattributed, decimal Finished, decimal Seconds, int Limited);

    public static ReadyWeeklyDecision Decide(ReadyResolvedInputs input, ReadyWorkoutEvidence evidence,
        IReadOnlyList<StrengthExerciseCatalogEntry> catalog, IEnumerable<ReadyTemplate> templates,
        IReadOnlyDictionary<int,string> primary, CancellationToken ct = default) =>
        Decide(input, evidence, catalog, templates, primary, new Work(), ct);

    internal static ReadyWeeklyDecision Decide(ReadyResolvedInputs input, ReadyWorkoutEvidence evidence,
        IReadOnlyList<StrengthExerciseCatalogEntry> catalog, IEnumerable<ReadyTemplate> templates,
        IReadOnlyDictionary<int,string> primary, Work work, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (input.Schedule != ReadySchedule.Undated || input.PreferredStrengthDays != 2 ||
                !input.Activities.Value.SequenceEqual([WorkoutActivityType.GeneralStrength]))
                return new(SearchFailure,"Retry",["MinimumSearchIncomplete"],[]);
            var names = StrengthTemplateCatalog.ForSchedule(2).OrderBy(t => t.SessionIndex).Select(t => t.TemplateId).ToArray();
            var reasons = new SortedSet<string>(StringComparer.Ordinal);
            var admitted = new List<ReadyTemplate>();
            var variants = new Dictionary<(string Id, string Version), Variant?>();
            int countA = 0, countB = 0, slotsA = 0, slotsB = 0;
            foreach (var t in templates)
            {
                ct.ThrowIfCancellationRequested();
                if (t.Activity != WorkoutActivityType.GeneralStrength) continue;
                var key = (t.Floor.TemplateId, t.VariantId);
                // Without a reviewed floor, another schedule's day adds nothing to these two and only spends the row budget.
                if (Claimless(t) && !names.Contains(key.TemplateId)) continue;
                var n = t.Slots.Count;
                if (key.TemplateId == names[0]) { countA++; slotsA = Math.Max(slotsA, n); }
                if (key.TemplateId == names[1]) { countB++; slotsB = Math.Max(slotsB, n); }
                // A missing side produces zero pairs; the shared record/row limits still bound single search.
                if ((long)countA * countB > MaxPairs || n > MaxSlots || (long)slotsA + slotsB > MaxSlots)
                    throw new Bound();
                work.Retain(); // bounded variant descriptor, even for an untrusted/duplicate variant
                var slots = new List<ReadySlot>(n);
                foreach (var slot in t.Slots)
                {
                    var rows = new List<ReadyDose?>();
                    foreach (var row in slot.Options)
                    { ct.ThrowIfCancellationRequested(); work.Row(); rows.Add(row); }
                    slots.Add(slot with { Options=rows });
                }
                admitted.Add(t with { Slots=slots.OrderBy(s=>s.Id,StringComparer.Ordinal).ToArray() });
            }
            var eligibility = ReadyWorkoutEligibility.Filter(catalog, input, evidence);
            var allowed = eligibility.EligibleCandidates.ToDictionary(e => e.ExerciseId);
            var injured = InjuryBlockedIds(eligibility);
            var lightDay = false;
            foreach (var original in admitted)
            {
                var t = original;
                ct.ThrowIfCancellationRequested();
                var key = (t.Floor.TemplateId, t.VariantId);
                if (variants.ContainsKey(key) || !TrustedTemplate(t, evidence))
                {
                    variants[key] = null;
                    reasons.Add("TemplateEvidenceMissing");
                    continue;
                }
                var options = t.Slots.Select(s=>Options(s,allowed)).ToArray();
                if (LeaveOutInjured(t, t.Slots, options, injured) is { } reduced)
                {
                    if (options.All(slot => slot.Length == 0)) { lightDay = true; continue; }
                    t = reduced;
                }
                if (Claimless(t)) options = Quickest(t, options);
                var n = options.Length;
                var remaining = new HashSet<int>[n + 1]; remaining[n] = [];
                for (var i=n-1; i>=0; i--)
                {
                    remaining[i] = new(remaining[i+1]);
                    remaining[i].UnionWith(options[i].Select(m => m.Dose.ExerciseId));
                }
                variants.Add(key, new(t, options, remaining));
            }
            var reviewed = variants.OrderBy(p=>p.Key.Id,StringComparer.Ordinal).ThenBy(p=>p.Key.Version,StringComparer.Ordinal)
                .Select(p => p.Value).OfType<Variant>().ToArray();
            var cap = input.MaximumMinutes[WorkoutActivityType.GeneralStrength] is { } mins ? mins * 60m : decimal.MaxValue;
            int? ceiling = input.Eligibility.Experience == ActivityExperience.Beginner ? WeeklyHypertrophyVolumeRule.Tier1HardCapSets : null;
            var groupIds = new Dictionary<string,int>(StringComparer.Ordinal);
            int Group(IReadOnlyDictionary<int,string> groups, int id)
            {
                if (!groups.TryGetValue(id, out var g) || string.IsNullOrWhiteSpace(g)) return -1;
                if (!groupIds.TryGetValue(g, out var index)) groupIds[g] = index = groupIds.Count;
                return index;
            }
            var weekMap = reviewed.SelectMany(v => v.Remaining[0]).Distinct().ToDictionary(id => id, id => Group(primary,id));
            static Dictionary<int,long> Vector(IEnumerable<ReadyMovement> moves, Func<int,int> group) =>
                moves.GroupBy(m => group(m.Dose.ExerciseId)).ToDictionary(g => g.Key, g => g.Sum(m => (long)m.Dose.WorkingSets));
            static string Signature(Dictionary<int,long> v) => string.Join(';',v.OrderBy(p => p.Key).Select(p => $"{p.Key}:{p.Value}"));
            bool WeekFits(Dictionary<int,long> vector, long sets) => ceiling is not { } limit || sets <= limit ||
                !vector.ContainsKey(-1) && vector.Values.All(v=>v<=limit);
            // Per required slot, attribute only a provable lower bound: all surviving choices must
            // have the same known group. Wrong/unknown/optional slots cannot justify pruning a path.
            Dictionary<int,long> RequiredAfter(Variant day, int index, Variant? following)
            {
                var lower = new Dictionary<int,long>();
                void Add(Variant v, int start)
                {
                    for (var i=start; i<v.Choices.Length; i++)
                    {
                        var required = v.Template.Floor.MinimumSetsBySlotId.GetValueOrDefault(v.Template.Slots[i].Id);
                        if (required == 0) continue;
                        var groups = v.Choices[i].Where(m => m.Dose.WorkingSets >= required)
                            .Select(m => weekMap[m.Dose.ExerciseId]).Distinct().Take(2).ToArray();
                        if (groups is [>=0]) lower[groups[0]] = lower.GetValueOrDefault(groups[0]) + required;
                    }
                }
                Add(day,index); if (following is not null) Add(following,0);
                return lower;
            }
            List<Path> Through(Variant day, List<Path> frontier, Variant? following, (int Limited,decimal Seconds)? costBound = null)
            {
                for (int i=0; i<day.Choices.Length && frontier.Count!=0; i++)
                {
                    var next = new List<Path>(); var keys = new HashSet<Key>();
                    var slot = day.Template.Slots[i];
                    var required = day.Template.Floor.MinimumSetsBySlotId.GetValueOrDefault(slot.Id);
                    var future = ceiling.HasValue ? RequiredAfter(day,i+1,following) : [];
                    foreach (var p in frontier)
                    {
                        foreach (var move in day.Choices[i].Cast<ReadyMovement?>().Append(null))
                        {
                            ct.ThrowIfCancellationRequested(); work.Attempt();
                            if (move is null && required > 0 || move is not null &&
                                (move.Dose.WorkingSets < required || p.Day.Any(x=>x.Dose.ExerciseId==move.Dose.ExerciseId))) continue;
                            var seconds = p.Seconds + (move?.TotalSeconds ?? 0);
                            if (seconds > cap) { reasons.Add("TimeCapExceeded"); continue; }
                            // Admitted movement times are nonnegative. An equal-cost prefix may still win a tie.
                            int limited = p.Limited + (move?.Dose.GoalFallback == true ? 1 : 0);
                            if (costBound is { } bound && (limited,seconds).CompareTo(bound)>0) continue;
                            ReadyMovement[] used = move is null ? p.Day : [..p.Day,move];
                            long sets = used.Sum(m => (long)m.Dose.WorkingSets);
                            if (used.Length > day.Template.MaximumExercises || sets > day.Template.MaximumWorkingSets ||
                                used.Length + day.Choices.Length-i-1 < day.Template.Floor.MinimumExercises ||
                                !WithinMuscleCeiling(day.Template,used)) continue;
                            var weekly = Vector(p.First.Concat(used), id=>weekMap[id]);
                            long weekSets = weekly.Values.Sum();
                            if (!WeekFits(weekly,weekSets) || ceiling is { } limit &&
                                future.Any(kv=>kv.Value+weekly.GetValueOrDefault(kv.Key)>limit)) continue;
                            var local = day.Template.DirectSetCeiling.HasValue
                                ? Signature(Vector(used,id=>Group(day.Template.PrimaryMuscles!,id))) : "";
                            var key = new Key(used.Length,sets,string.Join(',',used.Select(m=>m.Dose.ExerciseId)
                                .Where(day.Remaining[i+1].Contains).Order()),local,weekSets,Signature(weekly),
                                weekly.ContainsKey(-1),p.Finished,seconds,limited);
                            if (keys.Contains(key)) continue;
                            work.Retain(); keys.Add(key); next.Add(p with { Day=used, Seconds=seconds, Limited=limited });
                        }
                    }
                    frontier = next;
                }
                return frontier;
            }
            ReadyPrescription[]? best = null;
            bool partialCoverage = false;
            ReadyPrescription? Witness(Variant v, ReadyMovement[] moves, decimal seconds)
            {
                if (moves.Length < v.Template.Floor.MinimumExercises ||
                    moves.Sum(m=> (long)m.Dose.WorkingSets) < v.Template.Floor.MinimumWorkingSets) return null;
                var witness = Make(v.Template,[..moves],seconds);
                return IsWitness(witness,v.Template,v.Choices,cap) ? witness :
                    throw new InvalidOperationException("InvalidDayWitness");
            }
            (int Limited,decimal Seconds)? SingleCostBound(Variant v, bool preferredProbe)
            {
                if (v.Template.Floor.MinimumExercises > 1) return null;
                (int Limited,decimal Seconds)? bound = null;
                foreach (var choices in v.Choices)
                foreach (var move in choices)
                {
                    ct.ThrowIfCancellationRequested(); work.Attempt();
                    var cost = v.Overhead + move.TotalSeconds;
                    var rank = (move.Dose.GoalFallback ? 1 : 0,cost);
                    if (cost > cap || bound is { } incumbent && rank.CompareTo(incumbent) >= 0) continue;
                    List<ReadyMovement> singleton = [move];
                    if (WeekFits(Vector(singleton, id=>weekMap[id]), move.Dose.WorkingSets) &&
                        IsWitness(Make(v.Template,singleton,cost),v.Template,v.Choices,cap))
                        bound = rank;
                }
                // A goal may prescribe one working set while a template requires two in total.
                // A genuinely witnessed short combination can also bound this same-class search.
                if (bound is null && preferredProbe)
                {
                    List<ReadyMovement> seed = [];
                    var cost = v.Overhead;
                    foreach (int i in Enumerable.Range(0, v.Choices.Length)
                        .OrderByDescending(i => v.Template.Floor.MinimumSetsBySlotId.GetValueOrDefault(v.Template.Slots[i].Id)))
                    {
                        ReadyMovement? cheapest = null;
                        foreach (var move in v.Choices[i])
                        {
                            ct.ThrowIfCancellationRequested(); work.Attempt();
                            if (move.Dose.WorkingSets < v.Template.Floor.MinimumSetsBySlotId.GetValueOrDefault(v.Template.Slots[i].Id) ||
                                seed.Any(x=>x.Dose.ExerciseId==move.Dose.ExerciseId)) continue;
                            if (cheapest is null || move.TotalSeconds < cheapest.TotalSeconds) cheapest = move;
                        }
                        if (cheapest is null) continue;
                        seed.Add(cheapest); cost += cheapest.TotalSeconds;
                        if (WeekFits(Vector(seed,id=>weekMap[id]),seed.Sum(m=>(long)m.Dose.WorkingSets)) &&
                            IsWitness(Make(v.Template,seed,cost),v.Template,v.Choices,cap)) return (seed.Count(m => m.Dose.GoalFallback), cost);
                    }
                }
                return bound;
            }
            void Search(Variant a, Variant? b, bool preferredProbe = false)
            {
                work.Retain();
                var front = Through(a,[new([],[],0,a.Overhead)],b,b is null ? SingleCostBound(a,preferredProbe) : null);
                if (b is not null)
                {
                    var boundary = new List<Path>(); var seen = new HashSet<(decimal,string,int)>();
                    foreach (var path in front)
                    {
                        ct.ThrowIfCancellationRequested(); work.Attempt();
                        if (Witness(a,path.Day,path.Seconds) is null) continue;
                        var key = (path.Seconds,Signature(Vector(path.Day,id=>weekMap[id])),path.Limited);
                        if (seen.Contains(key)) continue;
                        work.Retain(); seen.Add(key); boundary.Add(new(path.Day,[],path.Seconds,b.Overhead,path.Limited));
                    }
                    front = Through(b,boundary,null);
                }
                foreach (var path in front)
                {
                    ct.ThrowIfCancellationRequested();
                    var last = Witness(b ?? a,path.Day,path.Seconds);
                    if (last is null) continue;
                    if (best is not null && (best.Sum(p=>Rank(p).Limited),best.Sum(p=>p.TotalSeconds)).CompareTo((path.Limited,path.Finished+path.Seconds)) <= 0) continue;
                    if (b is null) best = [last];
                    else
                    {
                        var first = Witness(a,path.First,path.Finished);
                        var weekly = Vector(path.First.Concat(path.Day), id=>weekMap[id]);
                        if (first is null || !WeekFits(weekly,weekly.Values.Sum()))
                            throw new InvalidOperationException("InvalidWeeklyWitness");
                        best = [first,last];
                    }
                    partialCoverage = best[0].Movements.Count < a.Choices.Length ||
                        b is not null && last.Movements.Count < b.Choices.Length;
                }
            }
            // Cardinality precedes preference. Exhaust a preferred pair proof and then all pairs
            // before a preferred single competes. All passes consume the original shared meter.
            var hasFallback = reviewed.Any(v => v.Choices.Any(slot => slot.Any(m => m.Dose.GoalFallback)));
            var preferred = hasFallback ? reviewed.Select(v => v with
            {
                Choices = v.Choices.Select(slot => slot.Where(m => !m.Dose.GoalFallback).ToArray()).ToArray()
            }).Where(v => Enumerable.Range(0,v.Choices.Length).All(i =>
                v.Template.Floor.MinimumSetsBySlotId.GetValueOrDefault(v.Template.Slots[i].Id) is var need &&
                (need == 0 || v.Choices[i].Any(m => m.Dose.WorkingSets >= need)))).ToArray() : reviewed;
            void Pairs(Variant[] variants)
            {
                foreach (var a in variants.Where(v => v.Template.Floor.TemplateId==names[0]))
                foreach (var b in variants.Where(v => v.Template.Floor.TemplateId==names[1])) Search(a,b);
            }
            Pairs(preferred);
            if (best is null && hasFallback) Pairs(reviewed);
            // Where a floor was reviewed it wins; a template with no claim only fills in when none of those fits.
            foreach (var claimless in new[] { false, true })
            {
                if (best is null) foreach (var v in preferred.Where(v => Claimless(v.Template) == claimless)) Search(v,null,hasFallback);
                if (best is null && hasFallback) foreach (var v in reviewed.Where(v => Claimless(v.Template) == claimless)) Search(v,null);
            }
            ct.ThrowIfCancellationRequested();
            if (best is null && lightDay) return new(NoFit,"ViewConstraints",[InjuryLightDay],[]);
            if (best is null)
            {
                foreach (var reason in eligibility.Decisions.Where(d=>d.Status!=ExerciseEligibilityStatus.Eligible).SelectMany(d=>d.Reasons))
                    reasons.Add(reason.ToString());
                if (reviewed.Length != 0) reasons.Add("NoReviewedDoseCombinationWithinConstraints");
                reasons.Add(allowed.Count == 0 ? "NoEligibleExercise" : "NoReviewedPrescriptionFits");
                return new(NoFit,"ViewConstraints",reasons.ToArray(),[]);
            }
            reasons.Clear();
            if (input.Activities.Origin==ReadyOrigin.Default || input.Goal.Origin==ReadyOrigin.Default ||
                input.Equipment.Origin==ReadyOrigin.Default) reasons.Add("DefaultsApplied");
            if (best.Any(p=>p.Movements.Any(m=>m.Dose.GoalFallback))) reasons.Add("GoalPriorityLimited");
            if (partialCoverage) reasons.Add("PartialMovementCoverage");
            if (best.Length < 2) reasons.Add("WeeklySequenceReduced");
            return new(reasons.Count==0 ? Ready : Adapted,"ViewSequence",reasons.ToArray(),best);
        }
        catch (Bound) { ct.ThrowIfCancellationRequested(); return new(SearchFailure,"Retry",["WeeklyFeasibilityWorkBoundExceeded"],[]); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException && !ct.IsCancellationRequested)
        { return new(SearchFailure,"Retry",["MinimumSearchIncomplete"],[]); }
    }
}
