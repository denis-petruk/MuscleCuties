using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Tests.V2;

public class GoalActivityCreditTests
{
    private static readonly DateOnly Today = new(2026, 1, 7); // Wednesday
    private const WorkoutActivityType Walk = WorkoutActivityType.Walking;
    private const WorkoutActivityType Strength = WorkoutActivityType.GeneralStrength;
    private static CardioActualRecordV2 Bout(Guid? id, int? seconds, int offset = 0) =>
        new(Walk, Today.AddDays(offset), seconds / 60, 3, 3600, 3, null, null)
        { CompletedSessionId = id, ObservedDurationSeconds = seconds };

    private static WorkoutGenerationInputV2 Mixed(params CardioActualRecordV2[] history) =>
        GoalProgrammingEngineTests.Input(UserGoal.MaintainHealth) with
        {
            AccountLocalDate = Today, SelectedActivities = new HashSet<WorkoutActivityType> {Strength, Walk},
            AvailableWeekdays = new HashSet<DayOfWeek> {Today.DayOfWeek},
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int> {{Strength, 90}, {Walk, 20}},
            PriorCardioActuals = history
        };

    [Theory]
    [InlineData(600, 8)]
    [InlineData(1200, 0)]
    public void OnlyDistinctCompletedSecondsReduceSelectedOptionalWork(int secondBout, int expected)
    {
        var first = Bout(Guid.NewGuid(), 125);
        var input = Mixed(first, first, Bout(null, 7200), Bout(Guid.NewGuid(), secondBout),
            Bout(Guid.NewGuid(), 7200, -3), Bout(Guid.NewGuid(), 7200, 1), Bout(Guid.NewGuid(), null));
        Assert.Equal((125 + secondBout) / 60, WorkoutProgressionAndRecoveryV2.CompletedMinutesThisWeek(
            Walk, Today, Today, input.PriorCardioActuals));
        var session = Assert.Single(WorkoutGenerationEngineV2.Generate(input).AdaptedSessions);
        Assert.NotEmpty(session.Exercises);
        Assert.Equal(expected, session.AttachedFinisher?.DurationMinutes ?? 0);
    }

    [Theory]
    [InlineData(5, 15)]
    [InlineData(20, 0)]
    public void CanonicalPreviewNeverRestoresCreditedWalkingAsALegacyCompanion(int completed, int remaining)
    {
        var source = Gate60V2GenerationTests.BuildCatalogSource(Equipment.FullGym,false) with
        {
            Goal = UserGoal.MaintainHealth, CurrentAccountLocalDate = Today,
            SelectedActivityTypes = new HashSet<int>{(int)Strength, (int)Walk},
            AvailableWeekdays = new HashSet<DayOfWeek>{Today.DayOfWeek},
            ActivitySessionDurationsMinutes = new Dictionary<int,int>{{(int)Strength,90},{(int)Walk,20}},
            PriorCardioActuals = [Bout(Guid.NewGuid(),completed*60)]
        };
        var request = new StrengthPlanPreviewRequestV020(WorkoutActivityDto.GeneralStrength, Today,
            new(Walk.ToString(),8,3,Today,true));
        var generation = WorkoutGenerationV2Service.GenerateFromPreviewSource(request,source);
        var legacy = new MixedActivityScheduleSessionV020((int)Walk, Today.DayOfWeek,20,false,1,null);
        var envelope = new StrengthPlanPreviewResponseV020("fixture","1","1","Feasible",0,[],[],[],[],
            new([legacy],[],[])) { GenerationV2 = GenerationPlanV2Mapper.ToPlan(generation,source) };
        var canonical = GenerationPlanV2Mapper.ForCanonicalUse(envelope);
        var session = Assert.Single(canonical.GenerationV2!.Sessions);
        Assert.NotEmpty(session.Exercises);
        Assert.Equal(remaining, session.AttachedFinisher?.DurationMinutes ?? 0);
        Assert.Equal(session.EstimatedTotalMinutes,Assert.Single(canonical.MixedActivitySchedule!.Sessions).DurationMinutes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptionalWalkNeverBuysEvenOneMoreSecondOfRequiredStrength(bool oneSecondOver)
    {
        var input = Mixed() with { Goal = UserGoal.MuscleTone };
        var exactSetup = 10m / 1.05m - 6m - 1.25m - 0.6m;
        var row = input.Catalog.First() with { SetupMinutes = exactSetup + (oneSecondOver ? 1m / 60m : 0m) };
        var plan = WorkoutGenerationEngineV2.Generate(input with
        {
            Catalog = [row],
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int> { [Strength] = 10, [Walk] = 20 }
        });
        var strengthDays = plan.AdaptedSessions.Where(s => s.Exercises.Count > 0);
        if (oneSecondOver)
        {
            Assert.Empty(strengthDays);
            Assert.DoesNotContain(plan.AdaptedSessions, s => s.AttachedFinisher is not null);
            Assert.Contains(WorkoutGenerationEngineV2.NoFitWithinTimeBudgetCode, plan.LimitationCodes);
        }
        else
        {
            var day = Assert.Single(strengthDays);
            Assert.Equal(20, day.AttachedFinisher?.DurationMinutes);
            Assert.Equal(day.EstimatedTotalMinutes, day.DurationBreakdown!.TotalMinutes + 20m);
            Assert.True(day.EstimatedTotalMinutes <= 30m);
            Assert.True(day.DurationBreakdown.TotalMinutes <= 10m);
        }
    }

    [Fact]
    public void UnknownConflictingAndOutOfWindowObservationsCannotCount()
    {
        var first = Bout(Guid.NewGuid(),300);
        Assert.Null(WorkoutProgressionAndRecoveryV2.CompletedMinutesThisWeek(Walk, Today, Today,
            [first, first with { ObservedDurationSeconds = 500 }, Bout(Guid.Empty, 999),
             Bout(Guid.NewGuid(), -3), Bout(Guid.NewGuid(),400,-3), Bout(Guid.NewGuid(),null)]));
        Assert.Null(WorkoutProgressionAndRecoveryV2.CompletedMinutesThisWeek(Walk, Today, Today.AddDays(7), [first]));
        Assert.Equal(0, WorkoutProgressionAndRecoveryV2.CompletedMinutesThisWeek(Walk, Today, Today, [Bout(Guid.NewGuid(),5)]));
    }

    [Fact]
    public void CompletedMinutesDoNotCreateAnExtraStandaloneBoutOrAlterNextWeek()
    {
        var input = Mixed(Bout(Guid.NewGuid(),600)) with
        {
            AvailableWeekdays = new HashSet<DayOfWeek>{DayOfWeek.Wednesday, DayOfWeek.Thursday},
            RequestedStrengthDaysPerWeek = 1
        };
        var current = WorkoutGenerationEngineV2.Generate(input).AdaptedSessions;
        Assert.NotEmpty(current);
        Assert.DoesNotContain(current,s=>s.Activity == Walk);
        Assert.Contains(WorkoutGenerationEngineV2.Generate(input with { AccountLocalDate=Today.AddDays(7) })
            .AdaptedSessions,s=>s.Activity == Walk);
    }

    [Fact]
    public void HistoryNeverCreatesAnOptInAndPoorRecoveryNeverAddsOptionalHealthWork()
    {
        var input = Mixed(Bout(Guid.NewGuid(), 60));
        foreach (var candidate in new[]{input with {SelectedActivities = new HashSet<WorkoutActivityType>{Strength}},
                     input with {DailyReadiness = new(1,3,1,5)}})
        {
            var day=Assert.Single(WorkoutGenerationEngineV2.Generate(candidate).AdaptedSessions);
            Assert.Equal(Strength,day.Activity);
            Assert.Null(day.AttachedFinisher);
        }
    }
}
