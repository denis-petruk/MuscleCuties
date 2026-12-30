using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Core.Domain.Workout.Planning.V2;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>What makes one feasible session better than another: her week, the day in it and her experience.</summary>
/// <param name="Week">Template ids of her week in training order.</param>
/// <param name="Day">Zero-based position of this session in that week.</param>
/// <param name="Novice">True when a skill or a bodyweight lift she may not have yet should not be the first choice.</param>
public sealed record ReadySessionPreference(IReadOnlyList<string> Week, int Day, bool Novice)
{
    /// <summary>Exercises of the plan she asked to change: an equally good one goes first, a worse one never does.</summary>
    public IReadOnlySet<int> Current { get; init; } = new HashSet<int>();
}

/// <summary>One template that already has a proven session, with every reviewed choice it was proven from.</summary>
internal sealed record ReadyTemplateProof(ReadyTemplate Template, ReadyMovement[][] Options, ReadyPrescription Minimum, decimal Cap);

/// <summary>Picks the best session among reviewed doses once the search has proven that one fits.
/// It never changes a dose, a floor, a ceiling or the time cap, and it returns the proven minimum when nothing better fits.</summary>
internal static class ReadySessionComposer
{
    private const int ChoicesPerSlot = 4;
    private const int OmittedMainSlot = -1000;
    private static readonly string[] MainSlots = ["knee-dominant", "hip-dominant", "upper-push", "upper-pull"];
    // Large compound lifts first, trunk last, so a tired trunk never limits a loaded lift.
    private static readonly string[] SlotOrder = [.. MainSlots, "goal-specific-accessory", "trunk"];
    private static readonly MovementPattern[] AccessoryByDay =
        [MovementPattern.KneeFlexion, MovementPattern.LateralRaise, MovementPattern.HipAbduction];
    private static readonly MovementPattern[] TrunkByDay =
        [MovementPattern.AntiExtension, MovementPattern.AntiRotation, MovementPattern.AntiLateralFlexion];

    /// <summary>Composes the days of the week up to this one, so a later day can avoid repeating an earlier exercise.</summary>
    internal static (ReadyTemplateProof Proof, ReadyPrescription Session) Compose(ReadyTemplateProof shortest,
        IReadOnlyDictionary<string, ReadyTemplateProof> proofs, IReadOnlyDictionary<int, ReviewedExerciseCandidate> catalog,
        ReadySessionPreference preference, CancellationToken ct)
    {
        var earlier = new HashSet<int>();
        var result = (Proof: shortest, Session: shortest.Minimum);
        for (var day = 0; day <= preference.Day; day++)
        {
            ct.ThrowIfCancellationRequested();
            var proof = proofs.GetValueOrDefault(preference.Week[day % preference.Week.Count]) ?? shortest;
            result = (proof, Best(proof, catalog, preference, day, earlier));
            earlier.UnionWith(result.Session.Movements.Select(m => m.Dose.ExerciseId));
        }
        return result;
    }

    private static ReadyPrescription Best(ReadyTemplateProof proof, IReadOnlyDictionary<int, ReviewedExerciseCandidate> catalog,
        ReadySessionPreference preference, int day, HashSet<int> earlier)
    {
        var (template, minimum) = (proof.Template, proof.Minimum);
        // Only a shorter reviewed dose fits her time, so there is no room to improve.
        if (minimum.Movements.Any(m => m.Dose.GoalFallback)) return Ordered(minimum);
        var preferred = StrengthTemplateCatalog.Templates.Single(t => t.TemplateId == template.Floor.TemplateId).Slots
            .ToDictionary(s => s.SlotId, s => s.PreferredPatterns);
        var slots = proof.Options.Where(options => options.Length > 0).Select(options =>
        {
            var id = options[0].SlotId;
            var required = template.Floor.MinimumSetsBySlotId.GetValueOrDefault(id);
            var ranked = options.Where(m => !m.Dose.GoalFallback && m.Dose.WorkingSets >= required)
                .Select(m => (Move: m, Score: Score(catalog[m.Dose.ExerciseId], id, preferred[id], preference, day, earlier)))
                .OrderByDescending(c => c.Score).ThenBy(c => c.Move.TotalSeconds).ThenBy(c => c.Move.Dose.ExerciseId).ToArray();
            // The quickest choice stays available, so a short session keeps every main movement.
            var kept = ranked.Take(ChoicesPerSlot).Concat(ranked.OrderBy(c => c.Move.TotalSeconds).Take(1))
                .Concat(ranked.Where(c => minimum.Movements.Contains(c.Move))).Distinct().ToArray();
            return (Id: id, Required: required, Choices: kept);
        }).OrderBy(s => Position(s.Id)).ToArray();
        var ceiling = new int[slots.Length + 1];
        for (var i = slots.Length - 1; i >= 0; i--)
            ceiling[i] = ceiling[i + 1] + Math.Max(0, slots[i].Choices.Select(c => c.Score).DefaultIfEmpty(0).Max());

        var chosen = new List<ReadyMovement>();
        ReadyPrescription? best = null;
        var bestScore = int.MinValue;
        void Visit(int index, decimal seconds, int score)
        {
            if (seconds > proof.Cap || score + ceiling[index] < bestScore ||
                score + ceiling[index] == bestScore && best is not null && seconds >= best.TotalSeconds) return;
            if (index == slots.Length)
            {
                var session = ReadyWorkoutMinimumSearch.Make(template, chosen, seconds);
                if (!ReadyWorkoutMinimumSearch.IsWitness(session, template, proof.Options, proof.Cap)) return;
                (best, bestScore) = (session, score);
                return;
            }
            foreach (var (move, value) in slots[index].Choices)
            {
                chosen.Add(move);
                Visit(index + 1, seconds + move.TotalSeconds, score + value);
                chosen.RemoveAt(chosen.Count - 1);
            }
            if (slots[index].Required == 0)
                Visit(index + 1, seconds, score + (MainSlots.Contains(slots[index].Id) ? OmittedMainSlot : 0));
        }
        Visit(0, minimum.PreparationSeconds + minimum.CooldownSeconds + minimum.FinisherSeconds, 0);
        return Ordered(best ?? minimum);
    }

    /// <summary>Fit to her equipment, experience and room to progress, from reviewed catalog metadata only.</summary>
    private static int Score(ReviewedExerciseCandidate item, string slot, IReadOnlySet<MovementPattern> preferred,
        ReadySessionPreference preference, int day, HashSet<int> earlier)
    {
        var novice = preference.Novice;
        var current = preference.Current.Contains(item.ExerciseId);
        var gear = item.RequiredEquipment ?? new HashSet<ExerciseEquipmentKind>();
        var ownBody = gear.All(g => g is ExerciseEquipmentKind.Bodyweight or ExerciseEquipmentKind.Sliders or ExerciseEquipmentKind.PullUpBar);
        var skill = Math.Max(1, item.SkillDemand ?? 1);
        var skillCost = novice ? (skill - 1) * 10 + (skill >= 3 ? 30 : 0) : (skill - 1) * 3;
        var repeated = earlier.Contains(item.ExerciseId);
        if (!MainSlots.Contains(slot))
        {
            var rotation = slot == "trunk" ? TrunkByDay : AccessoryByDay;
            // Always positive: a small extra is better than unused time, but never better than a good main lift.
            return Math.Max(1, 20 + (ownBody ? 0 : 4) + (rotation[day % rotation.Length] == item.Pattern ? 6 : 0) -
                skillCost - (repeated ? 8 : 0) - (current ? 12 : 0));
        }
        var fatigue = item.FatigueCost ?? 2;
        var score = 100 - skillCost - (repeated ? 25 : 0) - (current ? 25 : 0) + (preferred.Contains(item.Pattern) ? 12 : 0) -
            (int)(2 * Math.Max(0m, (item.SetupMinutes ?? 0m) - 1m)) -
            (fatigue == 1 ? 20 : 0); // too light to be the main lift of the slot
        if (!ownBody) score += gear.Contains(ExerciseEquipmentKind.ResistanceBand) ? 22 : 30; // the load can grow with her
        if (novice)
        {
            score -= 6 * Math.Max(0, fatigue - 3) + (item.UnilateralDoublesTime ? 6 : 0);
            // Her own weight cannot be made lighter for a press or a pull.
            if (ownBody && (slot is "upper-push" or "upper-pull")) score -= 60;
            if (gear.Contains(ExerciseEquipmentKind.Machine) || gear.Contains(ExerciseEquipmentKind.Cable)) score += 4;
        }
        else
        {
            score += 5 * fatigue;
            if (gear.Contains(ExerciseEquipmentKind.Barbell) || gear.Contains(ExerciseEquipmentKind.Dumbbell)) score += 6;
        }
        return score;
    }

    private static int Position(string slot) => Array.IndexOf(SlotOrder, slot) is >= 0 and var at ? at : SlotOrder.Length;

    private static ReadyPrescription Ordered(ReadyPrescription session) => session with
    { Movements = [.. session.Movements.OrderBy(m => Position(m.SlotId)).ThenBy(m => m.SlotId, StringComparer.Ordinal)] };
}
