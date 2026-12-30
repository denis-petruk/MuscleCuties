using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFieldState;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFailureKind;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>Combines intent and trusted restrictions before any candidate or date can be ranked.</summary>
public static class ReadyWorkoutInputResolver
{
    public static ReadyInputResult Resolve(ReadyWorkoutIntent request, ReadyWorkoutEvidence evidence, ReadyWorkoutFacts facts)
    {
        var p = evidence.Profile;
        var safety = evidence.Safety;
        static ReadyInputResult Stop(ReadyFailureKind kind, string reason) => new(null, new(kind, reason));

        if (facts.KnownSystemicStop || safety.SystemicHold is { State: Present, Value: true })
            return Stop(HardStop, "SystemicStop");
        if (safety.PopulationLimitation is { } limitation)
            return Stop(limitation is WorkoutPopulationScopeRule.AgeUnsupported or WorkoutPopulationScopeRule.PregnancyUnsupported
                ? HardStop : UnknownSafety, limitation);
        // A missing or stale screening answer does not stop the day: the default plan is offered and a gentle
        // prompt asks her to review her answers. Only a recorded "a professional must clear you" stops (above).
        if (safety.AccountDate is not { } today || today == default)
            return Stop(UnknownSafety, WorkoutPopulationScopeRule.DateUnavailable);
        var date = request.LocalDate ?? today;
        if (date < today) return Stop(InvalidData, "LocalDateInvalid");

        if (!ValidScalar(p.Goal) || !ValidScalar(p.Equipment) ||
            request.Goal is { } g && !Enum.IsDefined(g) || request.Equipment is { } eq && !Enum.IsDefined(eq))
            return Stop(InvalidData, "ProfileChoiceInvalid");
        var goal = Choice(request.Goal, p.Goal, UserGoal.MaintainHealth);
        var gear = Choice(request.Equipment, p.Equipment, Equipment.Bodyweight);

        if (!ValidSet(p.ExcludedExerciseIds, id => id > 0) || request.ExcludedExerciseIds?.Any(id => id <= 0) == true ||
            facts.RestrictedExerciseIds.Any(id => id <= 0) || facts.ProhibitedActivities.Any(a => !Enum.IsDefined(a)))
            return Stop(InvalidData, "ExclusionsInvalid");
        if (!ValidSet(p.Activities, Enum.IsDefined, allowAmbiguous: request.Activities is not null) ||
            request.Activities?.Any(a => !Enum.IsDefined(a)) == true)
            return Stop(InvalidData, "ActivitiesInvalid");
        if (ReadyWorkoutEligibility.RestrictionFailure(facts, evidence) is { } failure) return new(null, failure);
        var activities = ActivityIntent(request.Activities, p.Activities.Value, facts, today);
        if (activities.Value.Count == 0) return Stop(NoFit, "ActivitiesEmpty");

        var permitted = activities.Value.Where(a => !facts.ProhibitedActivities.Contains(a) && ActivityPermitted(a, facts, safety)).ToArray();
        if (permitted.Length == 0) return Stop(NoFit, "ActivitiesDisallowed");

        if (request.MaximumMinutes is < 0 || p.Minutes.State != Absent && p.Minutes.State != Present ||
            (p.Minutes.State == Present) != (p.Minutes.Value is not null) ||
            p.Minutes.Value?.Any(x => !Enum.IsDefined(x.Key) || x.Value < 0) == true)
            return Stop(InvalidData, "MinutesInvalid");
        var caps = new Dictionary<WorkoutActivityType, int?>();
        foreach (var a in permitted)
        {
            int? cap = request.MaximumMinutes;
            if (p.Minutes.Value?.TryGetValue(a, out var saved) == true)
                cap = cap.HasValue ? Math.Min(cap.Value, saved) : saved;
            if (cap != 0) caps.Add(a, cap);
        }
        if (caps.Count == 0) return Stop(NoFit, "ZeroTime");

        if (!ValidSet(p.Weekdays, Enum.IsDefined, allowAmbiguous: true) ||
            request.Weekdays?.Any(d => !Enum.IsDefined(d)) == true || facts.UnavailableDays.Any(d => !Enum.IsDefined(d)))
            return Stop(InvalidData,"WeekdaysInvalid");
        var days = (request.Weekdays ?? p.Weekdays.Value)?.ToHashSet();
        if (p.Weekdays.Value is { } savedDays) days!.IntersectWith(savedDays);
        days?.ExceptWith(facts.UnavailableDays);
        if (days?.Count == 0 || facts.UnavailableDays.Count == 7) return Stop(NoFit, "NoAvailableDates");
        DateOnly? next = null;
        if (days is not null)
        {
            // Look through next week's same weekday when the only permitted day is a rest day today.
            for (var offset = facts.RestToday && date == today ? 1 : 0; offset <= 7L * (facts.UnavailableDates.Count + 1L) && offset <= DateOnly.MaxValue.DayNumber - date.DayNumber; offset++)
            {
                var candidate = date.AddDays(offset);
                if (!facts.UnavailableDates.Contains(candidate) && days.Contains(candidate.DayOfWeek)) { next = candidate; break; }
            }
            if (next is null) return Stop(NoFit, "NoAvailableDates");
        }
        var schedule = next.HasValue ? (next == today ? ReadySchedule.Today : ReadySchedule.Future) :
            p.Weekdays.State == LegacyAmbiguous ? ReadySchedule.Unconfirmed : ReadySchedule.Undated;

        if (facts.StrengthExperience is { } exp && !Enum.IsDefined(exp))
            return Stop(InvalidData, "ExperienceInvalid");
        var experience = facts.StrengthExperience is null or ActivityExperience.Unknown ? ActivityExperience.Beginner : facts.StrengthExperience.Value;
        var equipment = StrengthPlanPreviewRule.AvailableEquipmentFor(gear.Value, facts.Capabilities).ToHashSet();
        if (p.Equipment.Value is { } savedGear)
            equipment.IntersectWith(StrengthPlanPreviewRule.AvailableEquipmentFor(savedGear, facts.Capabilities));
        var context = ReadyWorkoutEligibility.Context(request, evidence, facts, experience, equipment);
        return new(new(goal, gear, activities with { Value = permitted.Where(caps.ContainsKey).ToArray() }, context, caps, days,
            schedule, next, Math.Min(2, days?.Count ?? (7 - facts.UnavailableDays.Count))), null);
    }

    private static bool ValidScalar<T>(ReadyField<T?> f) where T : struct, Enum =>
        f.State == Absent && f.Value is null || f.State == Present && f.Value is { } x && Enum.IsDefined(x);

    private static bool ValidSet<T>(ReadyField<IReadOnlySet<T>> f, Func<T,bool> valid, bool allowAmbiguous = false) =>
        f.State == Present ? f.Value is not null && f.Value.All(valid) :
        f.Value is null && (f.State == Absent || allowAmbiguous && f.State == LegacyAmbiguous);

    private static ReadyChoice<T> Choice<T>(T? requested, ReadyField<T?> saved, T fallback) where T : struct =>
        requested is { } r ? new(r, ReadyOrigin.Explicit) : saved.Value is { } s ? new(s, ReadyOrigin.Saved) : new(fallback, ReadyOrigin.Default);

    private static ReadyChoice<IReadOnlyList<WorkoutActivityType>> ActivityIntent(IReadOnlySet<WorkoutActivityType>? requested,
        IReadOnlySet<WorkoutActivityType>? saved, ReadyWorkoutFacts facts, DateOnly today)
    {
        if (requested is not null) return new(requested.Order().ToArray(), ReadyOrigin.Explicit);
        if (saved is not null) return new(saved.Order().ToArray(), ReadyOrigin.Saved);
        var observed = facts.PriorCardio.Where(c => c.LocalDate != default && c.LocalDate <= today && c.DurationMinutes > 0 &&
            Enum.IsDefined(c.Activity) && c.Activity is not (WorkoutActivityType.Other or WorkoutActivityType.RestDay))
            .Select(c => c.Activity).ToHashSet();
        if (facts.PriorSets.Any(s => s.SessionId != Guid.Empty && s.ExerciseId > 0 && s.LocalDate != default && s.LocalDate <= today
            && s.CompletedAtUtc != default && s.SetNumber > 0 && s.SetKind == V2.SetKindV2.Working && s.RepsCompleted > 0 && s.LoadKg >= 0))
            observed.Add(WorkoutActivityType.GeneralStrength);
        return observed.Count > 0 ? new(observed.Order().ToArray(), ReadyOrigin.Observed) :
            new([WorkoutActivityType.GeneralStrength], ReadyOrigin.Default);
    }

    private static bool ActivityPermitted(WorkoutActivityType a, ReadyWorkoutFacts facts, ReadySafetyEvidence safety)
    {
        if (a is WorkoutActivityType.Hiit or WorkoutActivityType.RestDay or WorkoutActivityType.Other) return false;
        if (a is not (WorkoutActivityType.Swimming or WorkoutActivityType.RockClimbing or WorkoutActivityType.Yoga)) return true;
        if (safety.ActivityAnswers != Present || safety.AnswerRevision is null) return false;
        var matching = facts.ActivityAnswers.Where(answer => answer.Activity == a).Take(2).ToArray();
        return matching.Length == 1 && ActivitySafetyAnswersRule.Missing([a], matching).Count == 0 &&
            (a == WorkoutActivityType.Yoga || ActivitySafetyAnswersRule.Classify(matching[0]) == ActivitySafetyAnswerState.Safe);
    }
}
