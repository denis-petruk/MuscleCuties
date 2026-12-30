using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout.Planning.V2;

/// <summary>
/// Separates prescribed physical work from catalog-backed stimulus. Qualifying direct
/// sets are aggregated by real local date, or by sequence position in an undated plan.
/// </summary>
public static class MuscleAccountingRuleV2
{
    private static readonly MuscleGroupV2[] TrackedMuscles = Enum.GetValues<MuscleGroupV2>();

    /// <summary>Totals the direct and indirect work each muscle group receives in the week.</summary>
    public static MuscleAccountingSummaryV2 Evaluate(
        IReadOnlyList<PlannedSessionV2> sessions,
        IReadOnlyDictionary<int, ExerciseCatalogItemV2> catalogById,
        TrainingExperienceLevel experience,
        TrainingFocus focus)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        return EvaluateDelivered(sessions.Where(s => WorkoutPreferencesRule.IsStrengthStyle(s.Activity))
            .Select(s => new DeliveredStrengthOccurrenceV2(new(s.LocalDate, s.SessionIndex), s.Exercises)),
            catalogById, experience, focus);
    }

    public static MuscleAccountingSummaryV2 EvaluateDelivered(
        IEnumerable<DeliveredStrengthOccurrenceV2> occurrences,
        IReadOnlyDictionary<int, ExerciseCatalogItemV2> catalogById,
        TrainingExperienceLevel experience,
        TrainingFocus focus)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(catalogById);

        var directTotals = TrackedMuscles.ToDictionary(m => m, _ => 0m);
        var indirectTotals = TrackedMuscles.ToDictionary(m => m, _ => 0m);
        var directSetsByMuscleAndSlot = TrackedMuscles.ToDictionary(
            m => m,
            _ => new Dictionary<WeeklyCalendarSlotV2, decimal>());

        var totalPhysicalWorkingSets = 0;
        var hasKneeDominant = false;
        var hasKneeFlexion = false;
        var hasHipExtension = false;
        var dynamicCoreSlots = new HashSet<WeeklyCalendarSlotV2>();
        var deliveredSlots = new HashSet<WeeklyCalendarSlotV2>();
        var unattributedSets = 0;

        foreach (var session in occurrences)
        {
            // Multiple sessions on the same date are one exposure. Undated A/B are distinct.
            var slot = session.Slot.LocalDate.HasValue ? session.Slot with { SplitPosition = 0 } : session.Slot;
            foreach (var exercise in session.Exercises)
            {
                if (exercise.WorkingSets <= 0)
                    continue;

                // Unilateral exercises never double physical working-set count; warm-up sets never count.
                totalPhysicalWorkingSets += exercise.WorkingSets;

                deliveredSlots.Add(slot);
                if (!catalogById.TryGetValue(exercise.ExerciseId, out var item) ||
                    item.ReviewStatus != CatalogReviewStatusV2.ApprovedWithConditions)
                {
                    unattributedSets += exercise.WorkingSets;
                    continue;
                }

                if (item.Pattern is MovementPattern.SquatPattern or MovementPattern.Lunge)
                    hasKneeDominant = true;
                if (item.Pattern == MovementPattern.KneeFlexion)
                    hasKneeFlexion = true;
                if (item.Pattern is MovementPattern.HipHinge or MovementPattern.HipThrust)
                    hasHipExtension = true;
                if (item.VarietyTag == ExerciseVarietyTag.DynamicCore ||
                    (item.Pattern is MovementPattern.AntiExtension or MovementPattern.AntiRotation or MovementPattern.AntiLateralFlexion &&
                     item.VarietyTag != ExerciseVarietyTag.StaticCore))
                {
                    dynamicCoreSlots.Add(slot);
                }

                if (!item.HasReviewedMuscleContributions)
                {
                    unattributedSets += exercise.WorkingSets;
                    continue;
                }

                var credited = false;
                foreach (var group in item.MuscleContributions.Where(c => c.CreditPerWorkingSet > 0m &&
                    (c.Kind is MuscleContributionKind.Direct or MuscleContributionKind.Indirect) &&
                    directTotals.ContainsKey(c.Muscle)).GroupBy(c => c.Muscle))
                {
                    var contribution = group.OrderByDescending(c => c.Kind == MuscleContributionKind.Direct)
                        .ThenByDescending(c => c.CreditPerWorkingSet).First();
                    credited = true;

                    var sets = exercise.WorkingSets * contribution.CreditPerWorkingSet;
                    if (contribution.Kind == MuscleContributionKind.Direct)
                    {
                        directTotals[contribution.Muscle] += sets;
                        var byDate = directSetsByMuscleAndSlot[contribution.Muscle];
                        byDate[slot] = byDate.GetValueOrDefault(slot) + sets;
                    }
                    else if (contribution.Kind == MuscleContributionKind.Indirect)
                    {
                        indirectTotals[contribution.Muscle] += sets;
                    }
                }
                if (!credited) unattributedSets += exercise.WorkingSets;
            }
        }

        var entries = new List<MuscleAccountingEntryV2>(TrackedMuscles.Length);
        foreach (var muscle in TrackedMuscles)
        {
            var target = WorkoutPolicyV2.GetWeeklyVolumeTarget(muscle, experience, focus);
            var meaningfulDays = directSetsByMuscleAndSlot[muscle].Values
                .Count(setsOnDate => setsOnDate >= WorkoutPolicyV2.MeaningfulExposureMinimumDirectSets);
            var direct = directTotals[muscle];
            var indirect = indirectTotals[muscle];
            var meetsTarget = target.MinimumSets == 0 || direct >= target.MinimumSets;

            entries.Add(new MuscleAccountingEntryV2(
                muscle,
                direct,
                indirect,
                meaningfulDays,
                target,
                meetsTarget)
            {
                ExposureShortfall = meaningfulDays >= 2 || target.MinimumSets == 0 ? null :
                    deliveredSlots.Count < 2 ? ExposureShortfallV2.FewerThanTwoDeliveredOccurrences :
                    unattributedSets > 0 ? ExposureShortfallV2.MissingReviewedAttribution :
                    ExposureShortfallV2.InsufficientDeliveredDirectWork
            });
        }

        return new MuscleAccountingSummaryV2(
            TotalPhysicalWorkingSets: totalPhysicalWorkingSets,
            Muscles: entries,
            CoversKneeDominant: hasKneeDominant,
            CoversKneeFlexion: hasKneeFlexion,
            CoversHipExtension: hasHipExtension,
            CoversDirectCalves: directTotals[MuscleGroupV2.Calves] >= 2m,
            CoversDirectRearDelts: directTotals[MuscleGroupV2.RearDelts] >= 2m,
            DynamicCoreOccasions: dynamicCoreSlots.Count,
            CoversDirectBiceps: directTotals[MuscleGroupV2.Biceps] >= 1m,
            CoversDirectTriceps: directTotals[MuscleGroupV2.Triceps] >= 1m,
            CoversDirectHipAbduction: directTotals[MuscleGroupV2.HipAbductors] >= 2m)
        {
            StrengthOccurrences = deliveredSlots.Count,
            UnattributedPhysicalWorkingSets = unattributedSets
        };
    }
}
