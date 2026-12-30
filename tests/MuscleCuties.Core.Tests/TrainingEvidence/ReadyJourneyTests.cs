using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Tests.TrainingEvidence;

public sealed class ReadyJourneyTests
{
    [Theory]
    [InlineData(ReadyJourneyCases.Gym20, 20)]
    [InlineData(ReadyJourneyCases.Gym10, 10)]
    public void GymAccessAloneDoesNotGrantGearOrAnOverBudgetReadyVerdict(string id, int cap)
    {
        var profile = ScenarioSet.Replay(id);
        Assert.Equal(EquipmentAnswer.KnownGym, profile.Equipment);
        Assert.Equal(cap, profile.Minutes);
        var output = ReadyJourneyCases.At(id, "v2");
        Assert.NotEqual("Fault", output.Status);
        var offered = output.Sessions.Where(s => s.Exercises.Length > 0).ToArray();
        Assert.All(offered.SelectMany(s => s.Exercises), e =>
            Assert.True(e == TinyCatalogCases.SitToStand || e == TinyCatalogCases.WallPress));
        var verdict = OutcomeClassifier.For(profile, output, "v2");
        if (cap == 20)
        {
            Assert.NotEmpty(offered);
            Assert.Contains(verdict.Class, new[] { "usable", "reduced" });
            Assert.All(offered, s => Assert.True(s.EstimatedMinutes is > 0 && s.EstimatedMinutes <= cap));
        }
        if (offered.Any(s => s.EstimatedMinutes > cap))
            Assert.DoesNotContain(verdict.Class, new[] { "usable", "reduced" });
    }

    [Fact]
    public void AGoalChangeDoesNotGrantDifferentEquipment()
    {
        var gym = ScenarioSet.Replay(ReadyJourneyCases.Gym20);
        foreach (var goal in ScenarioSet.Goals)
        {
            var output = GenerationPaths.Run(gym with { Goal = goal }).Single(p => p.Path == "v2").Result;
            Assert.NotEqual("Fault", output.Status);
            Assert.True(output.OffersStrength);
            Assert.NotEmpty(output.Sessions.SelectMany(s => s.Exercises));
            Assert.All(output.Sessions.SelectMany(s => s.Exercises), id =>
                Assert.True(id == TinyCatalogCases.SitToStand || id == TinyCatalogCases.WallPress));
        }
    }

    [Fact]
    public void OnePermittedDayKeepsOneDatedFullBodyAttemptAndUnknownDaysInventNoDates()
    {
        var single = new Scenario(UserGoal.MaintainHealth, TrainingExperienceLevel.Beginner, DayMask: 1,
            Minutes: 60, Equipment: EquipmentAnswer.None);
        var dated = GenerationPaths.Run(single).Single(path => path.Path == "v2").Result;
        Assert.NotEqual("Fault", dated.Status);
        var offered = dated.Sessions.Where(session => session.Exercises.Length > 0).ToArray();
        var session = Assert.Single(offered);
        Assert.Equal(DayOfWeek.Monday, session.Day);
        Assert.InRange(session.EstimatedMinutes ?? 0m, 0.01m, 60m);
        Assert.Contains(WorkoutGenerationEngineV2.OneDayFullBodyAdvisoryCode, dated.Codes);
        Assert.All(dated.Sessions.Where(item => item.Exercises.Length > 0),
            item => Assert.Equal(DayOfWeek.Monday, item.Day));

        var unknown = new Scenario(UserGoal.MaintainHealth, TrainingExperienceLevel.Beginner, DayMask: null,
            Minutes: 60, Equipment: EquipmentAnswer.None);
        var undated = GenerationPaths.Run(unknown).Single(path => path.Path == "v2").Result;
        Assert.Equal("InvalidInput", undated.Status);
        Assert.Contains("AvailableWeekdaysMissingOrInvalid", undated.Codes);
        Assert.DoesNotContain(undated.Sessions, item => item.Exercises.Length > 0);
        Assert.All(undated.Sessions, item => Assert.Null(item.Day));
    }

    [Fact]
    public void UnknownOptionalFactsAreNotAClearanceOrAPersistedPlan()
    {
        var row = ScenarioSet.Replay(ReadyJourneyCases.NoOptional);
        Assert.Null(row.CyclePhase);
        Assert.Null(row.ReportedEnergyIntake);
        var preview = ReadyJourneyCases.At(row.Id, "canonical");
        Assert.NotEqual("Fault", preview.Status);
        Assert.False(WorkoutPlanningFlowRule.CanAutoActivateRequestedPlan(userRequested: true,
            replacesExistingPlan: false, feasible: preview.OffersStrength, persisted: false, hasLease: true,
            missingRequiredAnswers: false, styleChoiceRequired: false, reducedVolume: false));
        var stopped = ReadyJourneyCases.At(ReadyJourneyCases.SystemicStop, "v2");
        Assert.Equal("SafetyBlocked", stopped.Status);
        Assert.DoesNotContain(stopped.Sessions, s => s.Exercises.Length > 0);
    }
}
