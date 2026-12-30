using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>What a planned activity day can be today.</summary>
public enum PlannedActivityStart
{
    AsPlanned,
    /// <summary>A gentler activity takes the place of HIIT.</summary>
    Replaced,
    /// <summary>The HIIT history qualifies but was confirmed too long ago.</summary>
    ConfirmHiitHistory,
    /// <summary>An active injury restricts the activity and the plan names no permitted alternative.</summary>
    Blocked
}

/// <summary>The answer, with the replacing session when there is one.</summary>
public sealed record PlannedActivityDecision(PlannedActivityStart Start, ActivitySessionPrescription? Replacement = null);

/// <summary>
///     Decides from today's injuries and HIIT answers how a planned activity day starts. Only an active injury stops an
///     activity, and only that one. A HIIT history that no longer qualifies turns the day into easier cardio; asking her to
///     confirm it again would change nothing.
/// </summary>
public static class PlannedActivityStartRule
{
    private const int ShortestWithWarmup = 15;

    /// <summary>Applies the rule. <paramref name="plannedMinutes"/> is the whole length of the planned day, which a replacement never exceeds.</summary>
    public static PlannedActivityDecision Decide(WorkoutActivityType activity, IReadOnlySet<WorkoutActivityType> blocked,
        bool hiitHistoryQualifies, bool hiitCaptureCurrent, WorkoutActivityType? underlying, ActivitySessionPrescription light,
        decimal? plannedMinutes)
    {
        ArgumentNullException.ThrowIfNull(blocked);
        ArgumentNullException.ThrowIfNull(light);
        var isBlocked = blocked.Contains(activity);
        if (activity != WorkoutActivityType.Hiit) return new(isBlocked ? PlannedActivityStart.Blocked : PlannedActivityStart.AsPlanned);
        var cardio = HiitEligibilityEvidenceRule.IsSupportedUnderlyingCardioActivity(underlying) ? underlying : null;
        if (!isBlocked && hiitHistoryQualifies && cardio is not null)
            return new(hiitCaptureCurrent ? PlannedActivityStart.AsPlanned : PlannedActivityStart.ConfirmHiitHistory);
        var limit = Math.Min(plannedMinutes is > 0 ? plannedMinutes.Value : decimal.MaxValue,
            ActivityPrescriptionRule.HiitTotalSeconds / 60m);
        if (cardio is { } permitted && !blocked.Contains(permitted))
            return new(PlannedActivityStart.Replaced, Within(ActivityPrescriptionRule.Evaluate(new(permitted,
                ActivityExperience.Beginner, null, false, true, false, 0, false, false)).Sessions.Single(), limit));
        return isBlocked ? new(PlannedActivityStart.Blocked) : new(PlannedActivityStart.Replaced, Within(light, limit));
    }

    /// <summary>The session shortened in its main part to the limit, in whole minutes.</summary>
    private static ActivitySessionPrescription Within(ActivitySessionPrescription session, decimal limit)
    {
        var around = (session.WarmupMinutes ?? 0) + (session.CooldownMinutes ?? 0);
        if (around + (session.MainMinutes ?? 0) <= limit) return session;
        return limit < ShortestWithWarmup || limit <= around
            ? session with { WarmupMinutes = 0, MainMinutes = limit, CooldownMinutes = 0 }
            : session with { MainMinutes = decimal.Floor(limit - around) };
    }
}
