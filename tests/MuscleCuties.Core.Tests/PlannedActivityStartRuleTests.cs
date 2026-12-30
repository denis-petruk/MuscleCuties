using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;
using Xunit;

namespace MuscleCuties.Core.Tests;

public sealed class PlannedActivityStartRuleTests
{
    private static readonly ActivitySessionPrescription Light = InjuryLightDayRule.Choose(InjuryFlag.Shoulder, false);

    [Theory]
    [InlineData(true, true, WorkoutActivityType.Cycling, null, PlannedActivityStart.AsPlanned, null)]
    [InlineData(true, false, WorkoutActivityType.Cycling, null, PlannedActivityStart.ConfirmHiitHistory, null)]
    [InlineData(false, false, WorkoutActivityType.Cycling, null, PlannedActivityStart.Replaced, WorkoutActivityType.Cycling)]
    [InlineData(false, true, WorkoutActivityType.Cycling, null, PlannedActivityStart.Replaced, WorkoutActivityType.Cycling)]
    [InlineData(true, false, null, null, PlannedActivityStart.Replaced, WorkoutActivityType.Walking)]
    [InlineData(true, true, WorkoutActivityType.Cycling, WorkoutActivityType.Hiit, PlannedActivityStart.Replaced, WorkoutActivityType.Cycling)]
    [InlineData(true, true, null, WorkoutActivityType.Hiit, PlannedActivityStart.Blocked, null)]
    [InlineData(false, true, WorkoutActivityType.Running, WorkoutActivityType.Running, PlannedActivityStart.Replaced, WorkoutActivityType.Walking)]
    public void Hiit_starts_is_eased_or_asks_once(bool qualifies, bool current, WorkoutActivityType? underlying,
        WorkoutActivityType? blocked, PlannedActivityStart expected, WorkoutActivityType? replacement)
    {
        foreach (var minutes in new decimal?[] { null, 21.5m, 12, 60 })
        {
            var decision = PlannedActivityStartRule.Decide(WorkoutActivityType.Hiit,
                blocked is { } one ? new HashSet<WorkoutActivityType> { one } : [], qualifies, current, underlying, Light, minutes);
            Assert.Equal(expected, decision.Start);
            Assert.Equal(replacement, decision.Replacement?.Activity);
            if (decision.Replacement is not { } session) continue;
            // Never longer or harder than the HIIT day it replaces.
            Assert.InRange(session.WarmupMinutes!.Value + session.MainMinutes!.Value + session.CooldownMinutes!.Value,
                1, Math.Min(minutes ?? 21.5m, 21.5m));
            Assert.NotEqual(IntendedIntensity.Vigorous, session.Intensity);
            Assert.Null(session.IntervalWorkCount);
        }
    }

    [Theory]
    [InlineData(WorkoutActivityType.Running, PlannedActivityStart.Blocked)]
    [InlineData(WorkoutActivityType.RockClimbing, PlannedActivityStart.AsPlanned)]
    [InlineData(WorkoutActivityType.GeneralStrength, PlannedActivityStart.AsPlanned)]
    public void Only_the_restricted_activity_is_blocked(WorkoutActivityType activity, PlannedActivityStart expected) =>
        Assert.Equal(expected, PlannedActivityStartRule.Decide(activity, new HashSet<WorkoutActivityType>
            { WorkoutActivityType.Running, WorkoutActivityType.Hiit }, false, false, null, Light, 30).Start);
}
