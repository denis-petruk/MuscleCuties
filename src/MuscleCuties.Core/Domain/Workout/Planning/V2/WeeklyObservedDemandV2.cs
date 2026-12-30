using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Domain.Workout.Planning.V2;

/// <summary>Preference for candidate ranking only; never a safety limit or a required dose.</summary>
public sealed record WeeklyDemandPreference(WeeklyVolumeRange? StartingBand, int? PreferredDirectSets,
    int SuccessfulSetsInWindow, bool RepeatedShortfall, bool Returning);

public static class WeeklyObservedDemandV2
{
    /// <summary>Resolve once per region before comparing candidate weeks, not once per candidate.</summary>
    public static WeeklyDemandPreference Resolve(WorkoutGenerationInputV2 input, MuscleGroupV2 region, bool priority)
    {
        var today = input.AccountLocalDate;
        var rows = (input.PriorObservedSets ?? []).Where(s => s.SetKind == SetKindV2.Working && !s.IsDeloadSession &&
            s.SessionId != Guid.Empty && s.RepsCompleted > 0 && s.LocalDate <= today).ToArray();
        var experience = WorkoutExperiencePromotionRule.Resolve(input.EffectiveExperience, input.DistinctCompletedWorkoutDays);
        WeeklyVolumeRange? band = experience switch
        {
            _ when input.IsReturningAfterDetraining => priority ? new(6, 8) : new(4, 6),
            TrainingExperienceLevel.Advanced => null, // no universal advanced target
            TrainingExperienceLevel.Intermediate => priority ? new(8, 14) : new(6, 10),
            _ when Established(rows, today) => priority ? new(8, 10) : new(6, 8),
            _ => priority ? new(6, 8) : new(4, 6)
        };
        if (input.IsReturningAfterDetraining)
            return new(band, band!.MinimumSets, 0, false, true);

        var catalog = input.Catalog.Where(item => item.HasReviewedMuscleContributions &&
            item.RequiredEquipment.IsSubsetOf(input.AvailableEquipment) &&
            item.MuscleContributions.Any(c => c.Muscle == region && c.Kind == MuscleContributionKind.Direct &&
                c.CreditPerWorkingSet > 0)).ToLookup(item => item.ExerciseId);
        var successful = 0;
        var deficit = 0;
        foreach (var exercise in rows.Where(r => today.DayNumber - r.LocalDate.DayNumber < WorkoutPolicyV2.DetrainingGapDays)
                     .GroupBy(r => r.ExerciseId))
        {
            if (catalog[exercise.Key].ToArray() is not [var movement]) continue;
            var exposures = exercise.GroupBy(r => r.SessionId)
                .OrderByDescending(g => g.Max(r => r.CompletedAtUtc)).ThenBy(g => g.Key)
                .Select(g => Outcome(g.ToArray(), movement.IsUnilateral)).ToArray();
            successful += exposures.Where(e => e is { Short: false } &&
                today.DayNumber - e.Date.DayNumber < WorkoutPolicyV2.RollingLoadWindowDays).Sum(e => e!.Sets);
            if (exposures.Length >= 2 && exposures[0] is { Short: true } a &&
                exposures[1] is { Short: true } b && a.Slot == b.Slot && a.Load == b.Load &&
                a.CompletedAt != b.CompletedAt)
                deficit = Math.Max(deficit, a.Deficit);
        }

        int? target = band is null ? successful > 0 ? successful : null :
            Math.Clamp(successful, band.MinimumSets, band.MaximumSets);
        if (deficit > 0 && target is int known)
            target = Math.Max(0, known - deficit);
        return new(band, target, successful, deficit > 0, false);
    }

    // Compare the two completed occurrences against their own frozen prescriptions, not the next proposal.
    // Keep an unknown comparison in the sequence: never bridge it to manufacture a streak.
    private static Exposure? Outcome(ObservedSetRecordV2[] sets, bool unilateral)
    {
        var first = sets[0];
        var p = first.Prescription;
        if (p is null || p.DayId == Guid.Empty || string.IsNullOrWhiteSpace(p.Slot) ||
            p.RequiredWorkingSets <= 0 || p.MinimumReps <= 0 ||
            sets.Select(s => s.SetNumber).Distinct().Count() != sets.Length ||
            sets.Any(s => s.SetNumber < 1 || s.Prescription != p || s.LocalDate != first.LocalDate ||
                s.CompletedAtUtc != first.CompletedAtUtc || s.LoadKg != first.LoadKg || s.LoadKg < 0 ||
                !s.TechniqueAcceptable || s.RirActual is null ||
                (unilateral && (s.LeftSideReps is null || s.RightSideReps is null)))) return null;
        var qualifying = sets.Count(s => (unilateral ? Math.Min(s.LeftSideReps!.Value, s.RightSideReps!.Value) :
            s.RepsCompleted) >= p.MinimumReps);
        return new(first.LocalDate, first.CompletedAtUtc, p.Slot, first.LoadKg, qualifying,
            Math.Max(0, p.RequiredWorkingSets - qualifying));
    }

    private sealed record Exposure(DateOnly Date, DateTimeOffset CompletedAt, string Slot, decimal Load,
        int Sets, int Deficit)
    {
        public bool Short => Deficit > 0;
    }

    private static bool Established(ObservedSetRecordV2[] rows, DateOnly today)
    {
        var days = rows.Where(s => s.Prescription is { RequiredWorkingSets: > 0, MinimumReps: > 0 } p &&
            p.DayId != Guid.Empty && !string.IsNullOrWhiteSpace(p.Slot)).GroupBy(s => s.SessionId)
            .Select(g => g.First().LocalDate.DayNumber).ToArray();
        if (days.Length == 0) return false;
        var lastDay = days.Max();
        int since = today.DayNumber - lastDay;
        var recentWeeks = days.Select(d => (lastDay - d) / 7).ToHashSet();
        int streak = 0;
        while (recentWeeks.Contains(streak)) streak++;
        return GeneralStrengthFrequencyResolver.IsEstablishedResistanceHistory(streak,
            days.Count(d => today.DayNumber - d < 28) / 4m, since);
    }
}
