using MuscleCuties.UI.ViewModels.Workout;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The real clock, moved forward by the time a person needs between two sets.</summary>
internal sealed class SetClock : TimeProvider
{
    private TimeSpan _offset;
    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _offset;
    public void Pass(double seconds = 1) => _offset += TimeSpan.FromSeconds(seconds);
}

internal static class SetTaps
{
    /// <summary>Taps the main button until only the last set of the exercise is open.</summary>
    public static async Task CompleteSetsBeforeLastAsync(this WorkoutSessionViewModel page, SetClock clock)
    {
        while (page.CurrentExercise!.Sets.Count(set => !set.IsCompleted) > 1) await page.TapAsync(clock);
        clock.Pass();
    }

    /// <summary>Taps the main button until the page moves on from the exercise.</summary>
    public static async Task CompleteExerciseAsync(this WorkoutSessionViewModel page, SetClock clock)
    {
        var exercise = page.CurrentExercise;
        for (var tap = 0; tap < 20 && page.IsExerciseFlow && ReferenceEquals(exercise, page.CurrentExercise); tap++)
            await page.TapAsync(clock);
    }

    /// <summary>One deliberate tap, not a double one.</summary>
    public static Task TapAsync(this WorkoutSessionViewModel page, SetClock clock)
    {
        clock.Pass();
        return page.NextExerciseCommand.ExecuteAsync(null);
    }
}
