using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Core.Tests.V2;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.Core.Tests;

public class SavedGoalProgrammingTests
{
    private const WorkoutActivityDto General = WorkoutActivityDto.GeneralStrength;
    private const WorkoutActivityDto Volume = WorkoutActivityDto.HighVolumeStrength;
    private static readonly DateOnly Monday = new(2026, 1, 5);
    private static readonly Guid Owner = Guid.NewGuid();

    private sealed class Source(StrengthPlanPreviewSourceV020 profile) : IStrengthPlanPreviewSourceV020
    {
        public Task<StrengthPlanPreviewSourceV020?> LoadAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<StrengthPlanPreviewSourceV020?>(userId == Owner ? profile : null);
    }

    private static StrengthPlanPreviewSourceV020 Profile(UserGoal goal, params WorkoutActivityDto[] styles) =>
        Gate60V2GenerationTests.BuildCatalogSource(Equipment.FullGym, false) with {
            Goal = goal, ProfileTrainingExperience = TrainingExperienceLevel.Intermediate,
            AvailableWeekdays = Enum.GetValues<DayOfWeek>().ToHashSet(),
            SelectedActivityTypes = styles.Select(s => (int)s).ToHashSet(),
            ActivitySessionDurationsMinutes = styles.ToDictionary(s => (int)s, _ => 90)
        };

    private static StrengthPlanPreviewRequestV020 Request(WorkoutActivityDto? choice = null) =>
        new(General, Monday, new(Volume.ToString(), 16, 3, Monday.AddDays(-2), true),
            WarmupMinutes: 5, CooldownMinutes: 5) { ExplicitStrengthStyleChoice = choice };

    private static Task<StrengthPlanPreviewResponseV020> Preview(StrengthPlanPreviewSourceV020 data,
        StrengthPlanPreviewRequestV020 request) =>
        new WorkoutPlanningApplicationService(new(new Source(data)), null!, null!, null!, null!)
            .PreviewPlanAsync(Owner, request);

    private static void AssertCanonicalStyle(StrengthPlanPreviewResponseV020 result, WorkoutActivityDto style)
    {
        Assert.True(result.Status == "Feasible", $"{result.Status}: {string.Join(',',result.LimitationCodes)}");
        Assert.False(result.StrengthStyleChoiceRequired);
        Assert.Equal((int)style, result.EffectiveActivityTypeId);
        var exercises = result.GenerationV2!.Sessions.Where(s => s.Exercises.Count != 0).ToArray();
        Assert.NotEmpty(exercises);
        Assert.All(exercises,s => Assert.Equal((int)style,s.ActivityTypeId));
        Assert.Equal(exercises.SelectMany(s => s.Exercises).Select(e =>
            (e.ExerciseId,e.WorkingSets,e.MinRepetitions,e.MaxRepetitions,e.TargetRir,e.RestSeconds)),
            result.Sessions.SelectMany(s => s.Slots).Select(e =>
            (e.ExerciseId!.Value,e.Sets!.Value,e.MinimumRepetitions!.Value,e.MaximumRepetitions!.Value,
             e.RepetitionsInReserve!.Value,e.RestSeconds!.Value)));
    }

    [Theory]
    [InlineData(UserGoal.MaintainHealth, null, General)]
    [InlineData(UserGoal.MuscleTone, null, Volume)]
    [InlineData(UserGoal.MuscleTone, General, General)]
    [InlineData(UserGoal.MaintainHealth, Volume, Volume)]
    public async Task TwoFittingStylesDoNotRequireAnInterview(UserGoal goal, WorkoutActivityDto? explicitChoice,
        WorkoutActivityDto expected)
    {
        var profile = Profile(goal,Volume,General);
        var result = await Preview(profile,Request(explicitChoice));
        AssertCanonicalStyle(result,expected);
        if (explicitChoice is null)
            Assert.Contains(StrengthStyleSelectionRule.MultipleFittingStylesIdentifiedCode,result.AdvisoryCodes);
    }

    [Fact]
    public async Task SingleCompatibleStyleWinsAndMissingStyleHistoryIsNotAnInterview()
    {
        var onlyCompatible = await Preview(Profile(UserGoal.Strength, Volume), Request());
        AssertCanonicalStyle(onlyCompatible, Volume);
        Assert.DoesNotContain(StrengthStyleSelectionRule.MultipleFittingStylesIdentifiedCode,
            onlyCompatible.AdvisoryCodes);
        AssertCanonicalStyle(await Preview(Profile(UserGoal.MuscleTone,Volume,General) with
            { IsReturningAfterDetraining = true },Request()),General);
        AssertCanonicalStyle(await Preview(Profile(UserGoal.MuscleTone,Volume,General),
            Request() with { ActivityHistory = null }),General);
    }

    [Theory]
    [InlineData(WorkoutActivityDto.Walking)]
    [InlineData(Volume)]
    [InlineData((WorkoutActivityDto)200)]
    public async Task IncompatibleExplicitChoiceDoesNotSilentlyChangeStyle(WorkoutActivityDto incompatible)
    {
        var result = await Preview(Profile(UserGoal.Strength,General), Request(incompatible));
        Assert.NotEqual("Feasible",result.Status);
        Assert.Empty(result.Sessions);
        Assert.Null(result.GenerationV2);
    }

    [Fact]
    public async Task CardioOnlyAndRestrictedInputsCannotGenerateHiddenStrength()
    {
        var cardio = await Preview(Profile(UserGoal.Strength, WorkoutActivityDto.Walking),Request());
        var restricted = await Preview(Profile(UserGoal.MaintainHealth,General) with
            { RestrictedActivityTypes = new HashSet<int> { (int)General } },Request());
        foreach (var result in new[]{cardio,restricted})
        {
            Assert.Equal("Limited",result.Status);
            Assert.Empty(result.Sessions);
            Assert.Null(result.GenerationV2);
            Assert.Null(result.WeeklyCoverage);
        }
    }

    [Theory]
    [InlineData(UserGoal.MaintainHealth,8,15)]
    [InlineData(UserGoal.Strength,6,10)]
    public async Task SavedGoalDeterminesActualCanonicalDose(UserGoal goal, int min, int max)
    {
        var response = await Preview(Profile(goal,General) with {
            ProfileTrainingExperience = TrainingExperienceLevel.Beginner }, Request() with { ActivityHistory = null });
        AssertCanonicalStyle(response,General);
        var first = response.Sessions.First().Slots.First();
        Assert.Equal((min,max),(first.MinimumRepetitions,first.MaximumRepetitions));
        var missing = await Preview(Profile(goal,General) with { GoalAnswerMissing=true },Request());
        Assert.Equal("RequiredAnswersMissing",missing.Status);
        Assert.Null(missing.GenerationV2);
    }

    [Fact]
    public async Task ReadyGoalOverrideDoesNotOverwriteSavedGoal()
    {
        const string template = TemplateVolumeFloorRule.FullBody2DaySession1TemplateId;
        var data = Profile(UserGoal.MaintainHealth, General);
        var ids = data.Catalog.Select(x => x.Candidate.ExerciseId).ToHashSet();
        var e = ReadyWorkoutInputResolverTests.Evidence();
        data = data with {
            CurrentAccountLocalDate = Monday,
            ProfileTrainingExperience = TrainingExperienceLevel.Beginner,
            ReadyEvidence = e with {
                Profile = e.Profile with { Goal = new(ReadyFieldState.Present, data.Goal),
                    Equipment = new(ReadyFieldState.Present, data.Equipment) },
                MatchedReviewExerciseIds = ids, ReviewedExerciseConditions = ids.ToDictionary(id => id, _ => "fixture"),
                ProvenFloorTemplateIds = new HashSet<string> { template }
            },
            TemplateVolumeFloors = new Dictionary<string, ReviewedTemplateFloorDto> {
                [template] = new(template, 1, 1, new Dictionary<string,int> { ["knee-dominant"] = 1 })
            }
        };
        var source = new Source(data);
        var service = new WorkoutPlanningApplicationService(new(source), null!, null!, null!, new(source));
        var ready = await service.PreviewReadyAsync(Owner,new(Weekdays: [DayOfWeek.Monday],
            MaximumMinutes: 90, Goal: nameof(UserGoal.Strength), ActivityIds: [(int)General]),default);
        Assert.Contains("GoalStrength",ready.Reasons);
        var readySet = ready.Sessions.Single().Movements.First().Sets.First(s => s.Kind == "Working");
        Assert.Equal((6,10), (readySet.RepsMin,readySet.RepsMax));
        var saved = await service.PreviewPlanAsync(Owner,Request() with { ActivityHistory = null });
        AssertCanonicalStyle(saved,General);
        var slot = saved.Sessions.First().Slots.First();
        Assert.Equal((8,15),(slot.MinimumRepetitions,slot.MaximumRepetitions));
    }

    [Fact]
    public async Task IneligibleSelectedStyleDoesNotGenerateOrSilentlySwitch()
    {
        const WorkoutActivityDto highIntensity = WorkoutActivityDto.StrengthHighIntensity;
        var profile = Profile(UserGoal.Strength, General, highIntensity);
        var result = await Preview(profile, Request(highIntensity));
        Assert.NotEqual("Feasible",result.Status);
        Assert.Contains(ActivityPrescriptionRule.HighIntensitySaferAlternativeReviewMissing,result.LimitationCodes);
        Assert.Null(result.GenerationV2);
    }

    [Theory]
    [InlineData(UserGoal.FatLoss, 0, 20)]
    [InlineData(UserGoal.MuscleTone, 0, 20)]
    [InlineData(UserGoal.Strength, 0, 20)]
    [InlineData(UserGoal.MaintainHealth, 0, 20)]
    [InlineData(UserGoal.MaintainHealth, 5, 15)]
    [InlineData(UserGoal.MaintainHealth, 20, 0)]
    public async Task OptionalWalkPreservesExactStrengthAndIsIncludedOnce(UserGoal goal, int completed, int extra)
    {
        const WorkoutActivityDto walk = WorkoutActivityDto.Walking;
        var profile = Profile(goal, General, walk) with
        {
            CurrentAccountLocalDate = Monday,
            AvailableWeekdays = new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Thursday },
            ActivitySessionDurationsMinutes = new Dictionary<int,int> { [(int)General] = 30, [(int)walk] = 20 },
            PriorCardioActuals = completed == 0 ? [] :
                [new(WorkoutActivityType.Walking, Monday, completed, 3, null, 3, null, null)
                    { CompletedSessionId = Guid.NewGuid(), ObservedDurationSeconds = completed * 60 }]
        };
        var requested = Request();
        var only = await Preview(profile with { SelectedActivityTypes = new HashSet<int> { (int)General } }, requested);
        var mixed = await Preview(profile, requested);
        AssertCanonicalStyle(only, General);
        AssertCanonicalStyle(mixed, General);
        Assert.Equal(only.GenerationV2!.Sessions.Count, mixed.GenerationV2!.Sessions.Count);
        var host = mixed.GenerationV2.Sessions.First();
        foreach (var before in only.GenerationV2.Sessions)
        {
            var after = Assert.Single(mixed.GenerationV2.Sessions, s => s.SessionIndex == before.SessionIndex);
            Assert.Equal(before.Exercises, after.Exercises);
            Assert.Null(before.AttachedFinisher);
            Assert.InRange(before.EstimatedTotalMinutes, 0.01m, 30m);
            var walkMinutes = before.SessionIndex == host.SessionIndex ? extra : 0;
            if (walkMinutes == 0) Assert.Null(after.AttachedFinisher);
            else
            {
                Assert.Equal((int)walk, after.AttachedFinisher?.ActivityTypeId);
                Assert.Equal(walkMinutes, after.AttachedFinisher?.DurationMinutes);
            }
            var inclusive = before.EstimatedTotalMinutes + walkMinutes;
            Assert.Equal(inclusive, after.EstimatedTotalMinutes);
            Assert.Equal(inclusive, Assert.Single(mixed.MixedActivitySchedule!.Sessions,
                s => s.ActivityTypeId == (int)General && s.Weekday == after.Weekday).DurationMinutes);
            Assert.Equal(inclusive, Assert.Single(mixed.Sessions, s => s.SessionIndex == after.SessionIndex).EstimatedMinutes);
        }
        Assert.DoesNotContain(mixed.MixedActivitySchedule!.Sessions, s => s.ActivityTypeId == (int)walk);
        if (extra > 0) Assert.True(host.EstimatedTotalMinutes > 30);
        // Optional walking is never counted as strength work or a separate strength occurrence.
        Assert.NotNull(only.WeeklyCoverage);
        Assert.NotNull(mixed.WeeklyCoverage);
        Assert.Equal(only.WeeklyCoverage!.PhysicalWorkingSets, mixed.WeeklyCoverage!.PhysicalWorkingSets);
        Assert.Equal(only.WeeklyCoverage.StrengthOccurrences, mixed.WeeklyCoverage.StrengthOccurrences);
        Assert.Equal(only.WeeklyCoverage.Regions, mixed.WeeklyCoverage.Regions);
    }

    [Theory]
    [InlineData(UserGoal.Strength)]
    [InlineData(UserGoal.FatLoss)]
    [InlineData(UserGoal.MuscleTone)]
    [InlineData(UserGoal.MaintainHealth)]
    public async Task AttachedRunningIsNotAnExtraWalkAllowance(UserGoal goal)
    {
        const WorkoutActivityDto run = WorkoutActivityDto.Running;
        var profile = Profile(goal, General, run) with
        {
            CurrentAccountLocalDate = Monday,
            AvailableWeekdays = new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Thursday },
            ActivitySessionDurationsMinutes = new Dictionary<int,int> { [(int)General] = 30, [(int)run] = 20 }
        };
        var result = await Preview(profile, Request());
        AssertCanonicalStyle(result, General);
        Assert.All(result.GenerationV2!.Sessions, s =>
        {
            Assert.NotEmpty(s.Exercises);
            Assert.InRange(s.EstimatedTotalMinutes, .01m, 30m);
            if (s.AttachedFinisher is { } extra) Assert.Equal((int)run, extra.ActivityTypeId);
        });
        Assert.DoesNotContain(result.MixedActivitySchedule!.Sessions, s => s.ActivityTypeId == (int)run);
    }

    [Fact]
    public void PublicAdapterDoesNotRestoreAnExplicitlyEmptyOrRestrictedSelection()
    {
        var data = Profile(UserGoal.Strength, General);
        foreach (var source in new[]{data with { SelectedActivityTypes = new HashSet<int>() },
            data with { RestrictedActivityTypes = new HashSet<int>{ (int)General } }})
        {
            var result = WorkoutGenerationV2Service.GenerateFromPreviewSource(Request(),source);
            Assert.Empty(result.AdaptedSessions);
            Assert.Contains(StrengthStyleSelectionRule.NoSafeStrengthStyleFitCode,result.LimitationCodes);
        }
    }
}
