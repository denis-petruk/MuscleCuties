namespace MuscleCuties.Core.Domain.Workout;

/// <summary>The sets and reps of one exercise, which the minute estimate is computed from.</summary>
public readonly record struct WorkoutExerciseDose(int Sets, int Reps);

/// <summary>Session duration estimates and the minutes shown for completed workouts.</summary>
public static class WorkoutDurationRule
{
    private const int DefaultMinutes = 45;
    private const int MaximumMinutes = 240;
    private const int WarmupSeconds = 12 * 60;
    private const int TransitionSeconds = 3 * 60;

    /// <summary>Archive minutes, ties to even. Null means unrecorded; zero means positive time under one rounded minute.</summary>
    public static int? CompletedDisplayMinutes(int totalSeconds) =>
        totalSeconds > 0 ? (int)Math.Round(totalSeconds / 60d, MidpointRounding.ToEven) : null;

    /// <summary>Estimates the session length including the rest between sets.</summary>
    public static int EstimateStrengthMinutes(IReadOnlyList<WorkoutExerciseDose>? doses)
    {
        if (doses is null || doses.Count == 0 || doses.Count > 100)
            return DefaultMinutes;

        var valid = doses.Where(dose => dose.Sets is > 0 and <= 100 &&
                                        dose.Reps is > 0 and <= 1000).ToArray();
        if (valid.Length == 0)
            return DefaultMinutes;

        var seconds = WarmupSeconds + (long)(valid.Length - 1) * TransitionSeconds;
        foreach (var dose in valid)
        {
            seconds += (long)dose.Sets * dose.Reps * 4;
            seconds += (long)(dose.Sets - 1) * RestSeconds(dose.Reps);
            if (seconds > MaximumMinutes * 60L)
                return MaximumMinutes;
        }

        return Math.Clamp((int)Math.Ceiling(seconds / 60d), DefaultMinutes, MaximumMinutes);
    }

    /// <summary>The rest a rep range implies, longer for heavier ranges.</summary>
    private static int RestSeconds(int reps)
    {
        return reps <= 8 ? 150 : reps <= 10 ? 120 : 90;
    }
}
