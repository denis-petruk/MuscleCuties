using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Cycle;
using Xunit;

namespace MuscleCuties.Core.Tests;

public sealed class CycleReadinessSafetyRuleTests
{
    private const int Mild = 1;
    private const int Increased = 2;
    private const int PreviousDayOffset = -1;
    private static readonly DateOnly Today = new(2026, 10, 28);

    [Fact]
    public void UnexplainedOrIncreasedPainIsNewPain()
    {
        Assert.True(CycleReadinessSafetyRule.Evaluate(Today, CyclePhase.Unknown, false, Mild, null, []).NewPain);
        Assert.True(CycleReadinessSafetyRule.Evaluate(Today, CyclePhase.Unknown, false, Increased, Mild, []).NewPain);
        Assert.False(CycleReadinessSafetyRule.Evaluate(Today, CyclePhase.Unknown, false, Mild, Mild, []).NewPain);
    }

    [Fact]
    public void FamiliarMenstrualCrampsAreRoutineAndNewOrWorseningSymptomsOnlyAskForANotice()
    {
        var prior = new CycleSafetySymptom(Today.AddDays(PreviousDayOffset), "cramps", Mild);
        var current = new CycleSafetySymptom(Today, "cramps", Mild);
        var familiar = CycleReadinessSafetyRule.Evaluate(Today, CyclePhase.Menstrual, true, null, null, [prior, current]);
        Assert.False(familiar.NewPain);
        Assert.True(familiar.RoutineSymptoms);
        Assert.False(familiar.SymptomNotice);
        CycleReadinessSafetyDecision[] notices =
        [
            CycleReadinessSafetyRule.Evaluate(Today, CyclePhase.Unknown, false, null, null, [prior, current]),
            CycleReadinessSafetyRule.Evaluate(Today, CyclePhase.Menstrual, true, null, null,
                [prior, current with { Severity = Increased }]),
            CycleReadinessSafetyRule.Evaluate(Today, CyclePhase.Menstrual, true, null, null, [current])
        ];
        Assert.All(notices, notice => Assert.Equal(new CycleReadinessSafetyDecision(false, false, true), notice));
    }

    /// <summary>Owner decision 2026-12-22: no symptom, whatever its type, phase or severity, pauses a workout.</summary>
    [Fact]
    public void NoLoggedSymptomEverPausesAWorkout()
    {
        foreach (var type in Enum.GetNames<SymptomType>().Append("synthetic"))
            foreach (var phase in Enum.GetValues<CyclePhase>())
                for (var severity = Mild; severity <= CycleSymptomRule.MaximumSeverity; severity++)
                    Assert.False(CycleReadinessSafetyRule.Evaluate(Today, phase, phase != CyclePhase.Unknown, null, null,
                        [new CycleSafetySymptom(Today, type, severity)]).NewPain, $"{type} {phase} {severity}");
        Assert.True(CycleReadinessSafetyRule.Evaluate(Today, CyclePhase.Menstrual, true, Mild, null,
            [new CycleSafetySymptom(Today, "cramps", Mild)]).NewPain, "Reported pain still counts as new pain.");
    }
}
