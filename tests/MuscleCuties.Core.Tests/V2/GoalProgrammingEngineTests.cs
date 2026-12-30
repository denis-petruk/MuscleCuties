using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Core.Tests.TrainingEvidence;

namespace MuscleCuties.Core.Tests.V2;

public sealed class GoalProgrammingEngineTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly DateOnly Date = new(2026, 1, 5);
    private static ExerciseCatalogItemV2 Move(int id, MovementPattern pattern, bool compound) =>
        new(id, $"Movement {id}", pattern, [ExerciseMuscleContributionV2.Direct(MuscleGroupV2.Quadriceps)],
            new HashSet<ExerciseEquipmentKind>(), new HashSet<TrainingExperienceLevel>(), InjuryFlag.None,
            compound, false, true, .8m, 3, null);
    internal static WorkoutGenerationInputV2 Input(UserGoal goal) => new(Date,"UTC",new(1996,1,1),PregnancyStatus.No,
        TrainingExperienceLevel.Beginner,0,false,goal,TrainingFocus.Balanced,StrengthStyleV2.GeneralStrength,
        new HashSet<WorkoutActivityType>{WorkoutActivityType.GeneralStrength},new HashSet<DayOfWeek>{DayOfWeek.Monday},
        new Dictionary<WorkoutActivityType,int>{{WorkoutActivityType.GeneralStrength,60}},Equipment.Bodyweight,
        new HashSet<ExerciseEquipmentKind>(),[Move(1,MovementPattern.SquatPattern,true),Move(2,MovementPattern.KneeFlexion,false),
            Move(3,MovementPattern.HorizontalPush,true)]);
    private static PlannedExercisePrescriptionV2[] Work(WorkoutGenerationResultV2 result) =>
        result.AdaptedSessions.SelectMany(s=>s.Exercises).ToArray();

    [Theory]
    [InlineData(20)]
    [InlineData(60)]
    public void ReplayFrozenGymProfileWithoutRebaselining(int minutes)
    {
        var profile = ScenarioSet.Replay(ReadyJourneyCases.Gym20) with { Minutes = minutes };
        var work = ScenarioSet.Goals.Select(goal =>
        {
            var result = GenerationPaths.GenerateV2(profile with { Goal = goal });
            Assert.NotEmpty(Work(result));
            Assert.All(result.AdaptedSessions, session => Assert.True(session.EstimatedTotalMinutes <= minutes));
            var first = Work(result)[0];
            string tuple = $"{first.ExerciseId}: {first.WorkingSets}x{first.MinRepetitions}-{first.MaxRepetitions}, RIR {first.TargetRir}, rest {first.RestSeconds}";
            output.WriteLine($"{goal}, cap {minutes}: {result.AdaptedSessions.Count} sessions; {tuple}");
            return tuple;
        }).Distinct().Count();
        if (minutes == 60) Assert.Equal(4, work);
    }

    [Theory]
    [InlineData(UserGoal.FatLoss, 2,6,12,3,10,20)]
    [InlineData(UserGoal.MuscleTone, 2,6,15,3,10,20)]
    [InlineData(UserGoal.Strength, 2,6,10,3,6,15)]
    [InlineData(UserGoal.MaintainHealth, 1,8,15,4,10,20)]
    public void MatchedGoalsChangeTheActualDoseOnEngineAndPublicSource(UserGoal goal,int sets,int lo,int hi,int rir,int alo,int ahi)
    {
        var input = Input(goal);
        var generated = WorkoutGenerationEngineV2.Generate(input);
        var reversed = WorkoutGenerationEngineV2.Generate(input with { Catalog = input.Catalog.Reverse().ToArray() });
        Assert.Equal(generated.NormalizedPrescriptionHash,reversed.NormalizedPrescriptionHash);
        var source = GenerationPaths.GenerateV2(new(goal,TrainingExperienceLevel.Beginner,5,60,EquipmentAnswer.KnownGym));
        foreach(var result in new[]{generated,source})
        {
            var ex=Work(result).First(e=>e.IsPriorityOrCompound);
            Assert.Equal((sets,lo,hi,rir),(ex.WorkingSets,ex.MinRepetitions,ex.MaxRepetitions,ex.TargetRir));
            Assert.InRange(ex.RestSeconds,120,240);
            Assert.True(ex.PrescribedLoadKg is null or 0);
            Assert.All(result.AdaptedSessions,s=>Assert.InRange(s.EstimatedTotalMinutes,0m,60m));
        }
        var accessory = Assert.Single(Work(generated), x=>!x.IsPriorityOrCompound);
        Assert.Equal((alo,ahi),(accessory.MinRepetitions,accessory.MaxRepetitions));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToneFallbackRespectsExactCap(bool oneSecondOver)
    {
        var input = Input(UserGoal.MuscleTone);
        // 6 prep + 1x12x3s baseline + 1 warm-up set (75s) + 5% uncertainty; solve setup for a 10-minute fit.
        var exactSetup = 10m / 1.05m - 6m - 1.25m - 0.6m;
        var row = input.Catalog.First() with
        {
            SetupMinutes = exactSetup + (oneSecondOver ? 1m / 60m : 0m)
        };
        var result = WorkoutGenerationEngineV2.Generate(input with { Catalog = [row],
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int> { { WorkoutActivityType.GeneralStrength, 10 } } });
        if (oneSecondOver)
        {
            Assert.Empty(Work(result));
            Assert.Contains(WorkoutGenerationEngineV2.NoFitWithinTimeBudgetCode, result.LimitationCodes);
        }
        else
        {
            var exercise = Assert.Single(Work(result));
            var session = Assert.Single(result.AdaptedSessions);
            Assert.Equal(1, exercise.WorkingSets);
            Assert.Equal(12, exercise.MaxRepetitions);
            Assert.True(session.EstimatedTotalMinutes <= 10m);
            Assert.Equal(session.EstimatedTotalMinutes, session.DurationBreakdown!.TotalMinutes);
            Assert.Contains("GoalPriorityLimited", result.AdvisoryCodes);
            Assert.Contains(result.RuleTrace, trace => trace.StartsWith(WorkoutGenerationEngineV2.SingleSetFallbackCode, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void StrengthOrdersFamiliarMainFirstButNeverInfersLoadOrIgnoresRestriction()
    {
        var input = Input(UserGoal.Strength) with { EffectiveExperience=TrainingExperienceLevel.Intermediate,
            DistinctCompletedWorkoutDays=30, PriorObservedSets=[new(Guid.NewGuid(),3,Date.AddDays(-2),
                new DateTimeOffset(2026,1,3,12,0,0,TimeSpan.Zero),1,SetKindV2.Working,8,0)] };
        var work=Work(WorkoutGenerationEngineV2.Generate(input));
        Assert.Equal((3,3,6),(work[0].ExerciseId,work[0].MinRepetitions,work[0].MaxRepetitions));
        Assert.Equal(6,work.First(x=>x.ExerciseId==1).MinRepetitions);
        Assert.Equal(0m,work[0].PrescribedLoadKg);
        Assert.DoesNotContain(Work(WorkoutGenerationEngineV2.Generate(input with {PermanentlyExcludedExerciseIds=new HashSet<int>{3}})),
            x=>x.ExerciseId==3);
    }

    [Fact]
    public void GlutePriorityNeedsPositiveDirectCredit()
    {
        var input=Input(UserGoal.MuscleTone);
        var hip=Move(4,MovementPattern.HipThrust,true) with {IsGluteDominant=true};
        var unsupported = hip with {MuscleContributions=[new(MuscleGroupV2.GluteusMaximus,MuscleContributionKind.Direct,0)]};
        var supported=hip with {ExerciseId=5,MuscleContributions=[ExerciseMuscleContributionV2.Direct(MuscleGroupV2.GluteusMaximus)]};
        var result=WorkoutGenerationEngineV2.Generate(input with {Focus=TrainingFocus.GluteSpecialization,
            Catalog=[..input.Catalog,unsupported,supported]});
        Assert.Equal(5,Work(result)[0].ExerciseId);
    }

    [Fact]
    public void FatLossWithPoorRecoveryDoesNotIncreaseLoadOrAddCardio()
    {
        var input=Input(UserGoal.FatLoss);
        var loaded=input.Catalog.First() with {IsBodyweightOnly=false,MinimumLoadIncrementKg=2m};
        var sets=Enumerable.Range(1,2).SelectMany(n=>{
            var id=Guid.NewGuid(); var day=Date.AddDays(-7*n);
            return new[]{1,2}.Select(i=>new ObservedSetRecordV2(id,1,day,new(day.ToDateTime(TimeOnly.MinValue),TimeSpan.Zero),
                i,SetKindV2.Working,12,10,3));
        }).ToArray();
        input=input with {Catalog=[loaded],PriorObservedSets=sets,DailyReadiness=new(1,3,1,5)};
        var result=WorkoutGenerationEngineV2.Generate(input);
        Assert.Equal(10,Assert.Single(Work(result)).PrescribedLoadKg);
        Assert.All(result.AdaptedSessions,s=>{Assert.Null(s.AttachedFinisher);Assert.Equal(WorkoutActivityType.GeneralStrength,s.Activity);});
        input=input with { SelectedActivities=new HashSet<WorkoutActivityType> {WorkoutActivityType.GeneralStrength,WorkoutActivityType.Walking},
            PriorCardioActuals=[new(WorkoutActivityType.Walking,Date.AddDays(-8),15,null,null,3,null,null),
                new(WorkoutActivityType.Walking,Date.AddDays(-3),15,null,null,3,null,null)] };
        Assert.Equal(15,Assert.Single(WorkoutGenerationEngineV2.Generate(input).AdaptedSessions).AttachedFinisher?.DurationMinutes);
    }
}
