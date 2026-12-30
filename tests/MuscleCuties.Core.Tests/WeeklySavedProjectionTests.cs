using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.Catalog;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Core.Tests.V2;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using static System.DayOfWeek;

namespace MuscleCuties.Core.Tests;

public sealed class WeeklySavedProjectionTests
{
    private const WorkoutActivityDto General = WorkoutActivityDto.GeneralStrength;
    private static readonly DateOnly AnchorMonday = new(2026, 1, 5);
    private static readonly Guid Owner = Guid.NewGuid();

    private sealed class Source(StrengthPlanPreviewSourceV020 profile) : IStrengthPlanPreviewSourceV020
    {
        public Task<StrengthPlanPreviewSourceV020?> LoadAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<StrengthPlanPreviewSourceV020?>(userId == Owner ? profile : null);
    }

    private static StrengthPlanPreviewSourceV020 Profile(params DayOfWeek[] days) =>
        Gate60V2GenerationTests.BuildCatalogSource(Equipment.FullGym, false) with
        {
            Goal = UserGoal.Strength,
            CurrentAccountLocalDate = AnchorMonday,
            ProfileTrainingExperience = TrainingExperienceLevel.Intermediate,
            AvailableWeekdays = days.ToHashSet(),
            SelectedActivityTypes = new HashSet<int> { (int)General },
            ActivitySessionDurationsMinutes = new Dictionary<int, int> { [(int)General] = 90 }
        };

    private static StrengthPlanPreviewSourceV020 Requesting(StrengthPlanPreviewSourceV020 source, int count) =>
        source with { RequestedSessionsPerWeek = new Dictionary<int, int> { [(int)General] = count } };

    private static StrengthPlanPreviewRequestV020 Request(StrengthPlanPreviewSourceV020 source) =>
        new(General, source.CurrentAccountLocalDate ?? AnchorMonday,
            new(General.ToString(), 16, 3m, (source.CurrentAccountLocalDate ?? AnchorMonday).AddDays(-2), true),
            WarmupMinutes: 5, CooldownMinutes: 5);

    private static Task<StrengthPlanPreviewResponseV020> Preview(StrengthPlanPreviewSourceV020 source) =>
        new WorkoutPlanningApplicationService(new(new Source(source)), null!, null!, null!, null!)
            .PreviewPlanAsync(Owner, Request(source));

    private sealed record RegionTotal(decimal Direct, decimal Indirect, int Meaningful);

    // Independent recount: normalizes reviewed rows per exercise and region, counting each physical
    // working set once and grouping direct credit by its real local date.
    private static (int PhysicalSets, int Occurrences, Dictionary<string, RegionTotal> Regions) Recount(
        StrengthPlanPreviewSourceV020 source, StrengthPlanPreviewResponseV020 response)
    {
        var patterns = source.Catalog.ToDictionary(entry => entry.Candidate.ExerciseId, entry => entry.Candidate.Pattern);
        var contributions = source.MuscleContributionsByExerciseId!;
        var direct = new Dictionary<string, decimal>();
        var indirect = new Dictionary<string, decimal>();
        var directByDate = new Dictionary<string, Dictionary<DateOnly, decimal>>();
        var physical = 0;
        var dates = new HashSet<DateOnly>();
        foreach (var session in response.GenerationV2!.Sessions.Where(session => session.Exercises.Count > 0))
        {
            dates.Add(session.LocalDate);
            foreach (var exercise in session.Exercises)
            {
                physical += exercise.WorkingSets;
                var collapsed = new Dictionary<string, decimal>();
                foreach (var row in contributions[exercise.ExerciseId])
                {
                    if (row.Fraction <= 0m ||
                        MuscleAccountingTaxonomy.Map(row.MuscleGroup, patterns[exercise.ExerciseId]) is not { } target)
                        continue;
                    var region = RegionName(target);
                    collapsed[region] = collapsed.TryGetValue(region, out var existing)
                        ? Math.Max(existing, row.Fraction) : row.Fraction;
                }
                foreach (var (region, fraction) in collapsed)
                {
                    if (fraction >= 1m)
                    {
                        direct[region] = direct.GetValueOrDefault(region) + exercise.WorkingSets;
                        if (!directByDate.TryGetValue(region, out var byDate))
                            directByDate[region] = byDate = [];
                        byDate[session.LocalDate] = byDate.GetValueOrDefault(session.LocalDate) + exercise.WorkingSets;
                    }
                    else
                    {
                        indirect[region] = indirect.GetValueOrDefault(region) + exercise.WorkingSets * fraction;
                    }
                }
            }
        }
        var regions = Enum.GetNames<MuscleGroupV2>().ToDictionary(name => name, name => new RegionTotal(
            direct.GetValueOrDefault(name), indirect.GetValueOrDefault(name),
            directByDate.TryGetValue(name, out var byDate) ? byDate.Values.Count(sets =>
                sets >= WorkoutPolicyV2.MeaningfulExposureMinimumDirectSets) : 0));
        return (physical, dates.Count, regions);
    }

    private static string RegionName(MuscleAccountingTarget target) => target switch
    {
        MuscleAccountingTarget.GluteMaximus => nameof(MuscleGroupV2.GluteusMaximus),
        MuscleAccountingTarget.Adductors => nameof(MuscleGroupV2.HipAdductors),
        _ => target.ToString()
    };

    private static void AssertMatchesRecount(StrengthPlanPreviewSourceV020 source,
        StrengthPlanPreviewResponseV020 response)
    {
        Assert.NotNull(response.GenerationV2);
        Assert.NotNull(response.WeeklyCoverage);
        var coverage = response.WeeklyCoverage!;
        var (physical, occurrences, regions) = Recount(source, response);
        Assert.Equal(physical, coverage.PhysicalWorkingSets);
        Assert.Equal(occurrences, coverage.StrengthOccurrences);
        Assert.Equal(regions.Count, coverage.Regions.Count);
        foreach (var region in coverage.Regions)
        {
            var expected = regions[region.Region];
            Assert.Equal(expected.Direct, region.DirectSets);
            Assert.Equal(expected.Indirect, region.IndirectSets);
            Assert.Equal(expected.Meaningful, region.MeaningfulOccurrences);
        }
        var returnedRows = response.GenerationV2!.Sessions.Where(session => session.Exercises.Count > 0)
            .SelectMany(session => session.Exercises).ToArray();
        Assert.Equal(physical, returnedRows.Sum(exercise => exercise.WorkingSets));
        Assert.Equal(physical, response.Sessions.SelectMany(session => session.Slots)
            .Sum(slot => slot.Sets ?? 0));
        var anchor = source.CurrentAccountLocalDate ?? response.GenerationV2.AnchorLocalDate!.Value;
        foreach (var session in response.GenerationV2.Sessions)
        {
            if (session.LocalDate == default) continue;
            Assert.Equal(session.Weekday, session.LocalDate.DayOfWeek);
            if (session.Exercises.Count > 0)
                Assert.InRange(session.LocalDate.DayNumber, anchor.DayNumber, anchor.DayNumber + 6);
        }
        Assert.Equal(response.GenerationV2.Sessions.Count(session => session.Exercises.Count > 0),
            response.Sessions.Count);
    }

    [Fact]
    public async Task SavedWeekRecountMatchesReturnedRowsForPhysicalSetsAndCredits()
    {
        var source = Requesting(Profile(Monday, Thursday), 2);
        var response = await Preview(source);

        Assert.Equal("Feasible", response.Status);
        AssertMatchesRecount(source, response);
        var coverage = response.WeeklyCoverage!;
        Assert.True(coverage.Regions.Sum(region => region.DirectSets + region.IndirectSets) >
            coverage.PhysicalWorkingSets, "Secondary credit must stay separate from physical sets.");
        Assert.Contains(coverage.Regions, region => region.IndirectSets > 0m);
        Assert.Equal(0, coverage.UnattributedPhysicalWorkingSets);
        // Read-only preview never touches an accepted plan identity.
        Assert.Null(response.SourceActivePlanId);
        Assert.Null(response.SourceActiveRevisionId);
    }

    [Fact]
    public async Task SingleSavedDayKeepsFullBodyAttemptWithAdvisoryAndUnknownSecondExposure()
    {
        var source = Requesting(Profile(Monday), 1);
        var response = await Preview(source);

        Assert.Equal("Feasible", response.Status);
        Assert.Contains(WorkoutGenerationEngineV2.OneDayFullBodyAdvisoryCode, response.AdvisoryCodes);
        var session = Assert.Single(response.Sessions);
        Assert.Equal(Monday, session.PlannedWeekday);
        AssertMatchesRecount(source, response);
        Assert.Equal(1, response.WeeklyCoverage!.StrengthOccurrences);
        var back = Assert.Single(response.WeeklyCoverage.Regions, region => region.Region == nameof(MuscleGroupV2.Back));
        Assert.Equal(nameof(ExposureShortfallV2.FewerThanTwoDeliveredOccurrences), back.GapReason);
    }

    [Fact]
    public async Task SupersetsAndSubstitutionsCountEachPhysicalRowOnce()
    {
        var supersetSource = Requesting(Profile(Monday, Thursday) with
        {
            ActivitySessionDurationsMinutes = new Dictionary<int, int> { [(int)General] = 45 }
        }, 2);
        var response = await Preview(supersetSource);

        var supersetRows = response.GenerationV2!.Sessions.SelectMany(session => session.Exercises)
            .Where(exercise => exercise.SupersetGroupId is not null).ToArray();
        Assert.NotEmpty(supersetRows);
        AssertMatchesRecount(supersetSource, response);
        Assert.Equal(response.WeeklyCoverage!.PhysicalWorkingSets,
            response.GenerationV2.Sessions.SelectMany(session => session.Exercises).Sum(exercise => exercise.WorkingSets));

        // Equipment-driven substitutions keep returned rows and the ledger in agreement.
        var bodyweight = Gate60V2GenerationTests.BuildCatalogSource(Equipment.Bodyweight, false) with
        {
            Goal = UserGoal.Strength,
            CurrentAccountLocalDate = AnchorMonday,
            ProfileTrainingExperience = TrainingExperienceLevel.Intermediate,
            AvailableWeekdays = new HashSet<DayOfWeek> { Monday, Thursday },
            SelectedActivityTypes = new HashSet<int> { (int)General },
            ActivitySessionDurationsMinutes = new Dictionary<int, int> { [(int)General] = 90 },
            RequestedSessionsPerWeek = new Dictionary<int, int> { [(int)General] = 2 }
        };
        var bodyweightResponse = await Preview(bodyweight);
        Assert.Equal("Feasible", bodyweightResponse.Status);
        AssertMatchesRecount(bodyweight, bodyweightResponse);
        Assert.All(bodyweightResponse.GenerationV2!.Sessions.SelectMany(session => session.Exercises),
            exercise => Assert.Equal(nameof(SessionLoadStatusV2.BodyweightZeroAddedLoad), exercise.LoadStatus));
    }

    [Fact]
    public async Task GlutePrioritySurvivesShortSavedBudgetCap()
    {
        var balanced = Requesting(Profile(Monday, Thursday) with
        {
            ActivitySessionDurationsMinutes = new Dictionary<int, int> { [(int)General] = 45 },
            GluteFocus = false
        }, 2);
        var focused = balanced with { GluteFocus = true };

        var balancedResponse = await Preview(balanced);
        var focusedResponse = await Preview(focused);

        Assert.Equal("Feasible", focusedResponse.Status);
        AssertMatchesRecount(focused, focusedResponse);
        AssertMatchesRecount(balanced, balancedResponse);
        Assert.All(focusedResponse.GenerationV2!.Sessions, session =>
            Assert.InRange(session.EstimatedTotalMinutes, 0.01m, 45m));
        var focusedAbductors = focusedResponse.WeeklyCoverage!.Regions
            .Single(region => region.Region == nameof(MuscleGroupV2.HipAbductors));
        var balancedAbductors = balancedResponse.WeeklyCoverage!.Regions
            .Single(region => region.Region == nameof(MuscleGroupV2.HipAbductors));
        Assert.True(focusedAbductors.DirectSets > 0m);
        Assert.Equal(0m, balancedAbductors.DirectSets);
        Assert.True(focusedResponse.WeeklyCoverage.Regions
            .Single(region => region.Region == nameof(MuscleGroupV2.GluteusMaximus)).DirectSets > 0m);
    }

    [Fact]
    public async Task SavedIrregularScheduleKeepsWeekdayDateAndOccurrencesTogether()
    {
        var source = Requesting(Profile(Monday, Wednesday, Sunday), 2);
        var response = await Preview(source);

        Assert.Equal("Feasible", response.Status);
        AssertMatchesRecount(source, response);
        Assert.All(response.GenerationV2!.Sessions.Where(session => session.Exercises.Count > 0),
            session => Assert.True(Enum.IsDefined(session.Weekday)));
        Assert.Equal(response.WeeklyCoverage!.StrengthOccurrences,
            response.GenerationV2.Sessions.Where(session => session.Exercises.Count > 0)
                .Select(session => session.LocalDate).Distinct().Count());
    }

    [Fact]
    public async Task MissingReviewedEvidenceStaysUnknownRatherThanZero()
    {
        var source = Requesting(Profile(Monday, Thursday) with { MuscleContributionsByExerciseId = null }, 2);
        var response = await Preview(source);

        Assert.NotNull(response.GenerationV2);
        var coverage = response.WeeklyCoverage;
        if (coverage is null) return; // Absent evidence may withhold the summary; never invented zeroes.
        var rows = response.GenerationV2!.Sessions.Where(session => session.Exercises.Count > 0)
            .SelectMany(session => session.Exercises).ToArray();
        Assert.Equal(rows.Sum(exercise => exercise.WorkingSets), coverage.PhysicalWorkingSets);
        Assert.Equal(rows.Sum(exercise => exercise.WorkingSets), coverage.UnattributedPhysicalWorkingSets);
        Assert.All(coverage.Regions, region => Assert.Equal(0m, region.DirectSets));
        var back = coverage.Regions.Single(region => region.Region == nameof(MuscleGroupV2.Back));
        Assert.Equal("MissingReviewedAttribution", back.GapReason);
    }

    [Fact]
    public void LegacyEnvelopeWithoutSummaryDoesNotDisplayInventedZeroes()
    {
        var legacy = new StrengthPlanPreviewResponseV020("fixture", "1", "1", "Feasible", 0,
            [], [], [], []);
        Assert.Null(legacy.WeeklyCoverage);
        Assert.Same(legacy, GenerationPlanV2Mapper.ForCanonicalUse(legacy));
        Assert.Null(GenerationPlanV2Mapper.ForCanonicalUse(legacy).WeeklyCoverage);
    }

    private static GenerationSessionV2 StrengthSession(int index, DayOfWeek weekday, DateOnly date) =>
        new(index, weekday, date, (int)WorkoutActivityType.GeneralStrength, 6, 40m,
            [new GenerationExerciseV2(0, 1, "Synthetic press", 1, 2, 8, 12, 3, 90,
                nameof(SessionLoadStatusV2.BodyweightZeroAddedLoad), null, null, false, "Fixture")]);

    private static GenerationSessionV2 CompanionSession(int index, DayOfWeek weekday, DateOnly date,
        WorkoutActivityType activity) => new(index, weekday, date, (int)activity, 0, 30m, []);

    private static GenerationPlanV2 Plan(DateOnly anchor, params GenerationSessionV2[] sessions) =>
        new("Feasible", WorkoutPolicyV2.Version, WorkoutPolicyV2.InputContractVersion, "fixture",
            sessions.Length, "hash", [], [], [])
        {
            OwnsOptionalCardioAllocation = true,
            Sessions = sessions,
            AnchorLocalDate = anchor
        };

    private static StrengthPlanPreviewResponseV020 Envelope(GenerationPlanV2 plan) =>
        new("fixture", "1", "1", "Feasible", 0, [], [], [], []) { GenerationV2 = plan };

    [Fact]
    public void RelocatedCompanionMovesWeekdayAndLocalDateAcrossWeekBoundary()
    {
        var anchor = new DateOnly(2026, 1, 7); // Wednesday
        var monday = new DateOnly(2026, 1, 12);
        var sunday = new DateOnly(2026, 1, 11);
        var plan = Plan(anchor,
            StrengthSession(0, Monday, monday),
            CompanionSession(1, Monday, monday, WorkoutActivityType.Yoga),
            CompanionSession(2, Monday, monday, WorkoutActivityType.RockClimbing),
            StrengthSession(3, Sunday, sunday));

        var projected = GenerationPlanV2Mapper.ForCanonicalUse(Envelope(plan));
        var relocated = Assert.Single(projected.GenerationV2!.Sessions,
            session => session.ActivityTypeId == (int)WorkoutActivityType.RockClimbing);

        Assert.Equal(Sunday, relocated.Weekday);
        Assert.Equal(sunday, relocated.LocalDate);
        Assert.All(projected.GenerationV2.Sessions.Where(session => session.LocalDate != default), session =>
            Assert.Equal(session.Weekday, session.LocalDate.DayOfWeek));
        Assert.Equal(4, projected.GenerationV2.Sessions.Count);
        Assert.Equal(2, projected.GenerationV2.Sessions.Count(session => session.Exercises.Count > 0));
    }

    [Fact]
    public void SundayIsNotTheNotFoundSentinelForRelocation()
    {
        var monday = new DateOnly(2026, 1, 5);
        var plan = Plan(monday,
            StrengthSession(0, Monday, monday),
            CompanionSession(1, Monday, monday, WorkoutActivityType.Yoga),
            CompanionSession(2, Monday, monday, WorkoutActivityType.RockClimbing));

        var projected = GenerationPlanV2Mapper.ForCanonicalUse(Envelope(plan));

        Assert.DoesNotContain(projected.GenerationV2!.Sessions, session => session.Weekday == Sunday);
        Assert.Equal(2, projected.GenerationV2.Sessions.Count);
        Assert.All(projected.GenerationV2.Sessions, session => Assert.Equal(Monday, session.Weekday));
    }

    [Fact]
    public async Task LateCapacityTrimClearsStaleCoverageAndReportsRemovedStrength()
    {
        var source = Requesting(Profile(Monday, Thursday), 2);
        var response = await Preview(source);
        Assert.NotNull(response.WeeklyCoverage);
        var monday = response.GenerationV2!.Sessions[0].LocalDate;
        var thursday = response.GenerationV2.Sessions[1].LocalDate;
        var plan = response.GenerationV2 with
        {
            Sessions = response.GenerationV2.Sessions
                .Concat([
                    CompanionSession(10, Monday, monday, WorkoutActivityType.Yoga),
                    CompanionSession(11, Thursday, thursday, WorkoutActivityType.RockClimbing),
                    CompanionSession(12, Thursday, thursday, WorkoutActivityType.Hiit)
                ]).ToArray(),
            SessionCount = response.GenerationV2.Sessions.Count + 3
        };

        var projected = GenerationPlanV2Mapper.ForCanonicalUse(response with { GenerationV2 = plan });
        var sessions = projected.GenerationV2!.Sessions;

        Assert.Equal(1, sessions.Count(session => session.Exercises.Count > 0));
        Assert.Equal(sessions.Count, projected.GenerationV2.SessionCount);
        Assert.Contains("StrengthSessionsExceedAvailableWeekdays", projected.AdvisoryCodes);
        Assert.Null(projected.WeeklyCoverage);
        foreach (var day in sessions.GroupBy(session => session.Weekday))
        {
            Assert.InRange(day.Count(), 1, MixedActivityWeekScheduleRule.MaximumSessionsPerDay);
            Assert.Equal(day.Count(), day.Select(session => session.ActivityTypeId).Distinct().Count());
        }
    }

    [Fact]
    public void EngineCapacityRejectsOverflowingCompanionDayBeforeChoosingWinner()
    {
        var input = WorkoutGenerationEngineV2Tests.CreateBaseInput(
            [Monday, Wednesday, Friday], TrainingFocus.Balanced, StrengthStyleV2.GeneralStrength) with
        {
            RequestedStrengthDaysPerWeek = 3
        };
        var withoutCompanions = WorkoutGenerationEngineV2.Generate(input);
        Assert.Equal(3, withoutCompanions.AdaptedSessions.Count(session => session.Exercises.Count > 0));
        Assert.Contains(withoutCompanions.AdaptedSessions, session => session.Weekday == Monday);

        var withCompanions = WorkoutGenerationEngineV2.Generate(input with
        {
            CompanionSessions =
            [
                new WeeklyCompanionSlotV2(WorkoutActivityType.Yoga, Monday, false, 30m),
                new WeeklyCompanionSlotV2(WorkoutActivityType.RockClimbing, Monday, true, 30m)
            ]
        });
        var strengthDays = withCompanions.AdaptedSessions
            .Where(session => session.Exercises.Count > 0).ToArray();

        Assert.DoesNotContain(strengthDays, session => session.Weekday == Monday);
        Assert.Equal([Wednesday, Friday], strengthDays.Select(session => session.Weekday).ToArray());
        foreach (var day in new[] { Monday, Wednesday, Friday })
            Assert.InRange(strengthDays.Count(session => session.Weekday == day) +
                (day == Monday ? 2 : 0), 0, MixedActivityWeekScheduleRule.MaximumSessionsPerDay);
    }

    [Fact]
    public void SavedPreviewEngineRejectsHiitCompanionCollisionBeforeScoring()
    {
        var source = Requesting(Profile(Monday, Wednesday), 2);
        var baseline = WorkoutGenerationV2Service.GenerateFromPreviewSource(Request(source), source);
        Assert.Contains(baseline.AdaptedSessions, session => session.Weekday == Monday);

        var collided = WorkoutGenerationV2Service.GenerateFromPreviewSource(Request(source), source,
            companionSessions: [new WeeklyCompanionSlotV2(WorkoutActivityType.Hiit, Monday, true, 30m)]);
        var strengthDays = collided.AdaptedSessions
            .Where(session => session.Exercises.Count > 0).ToArray();

        Assert.DoesNotContain(strengthDays, session => session.Weekday == Monday);
        Assert.Equal([Wednesday], strengthDays.Select(session => session.Weekday).ToArray());
    }

    [Fact]
    public void SavedPreviewEngineRejectsCompanionDurationOverflowBeforeScoring()
    {
        var source = Requesting(Profile(Monday, Wednesday), 2);
        var baseline = WorkoutGenerationV2Service.GenerateFromPreviewSource(Request(source), source);
        Assert.Contains(baseline.AdaptedSessions, session => session.Weekday == Monday);

        var collided = WorkoutGenerationV2Service.GenerateFromPreviewSource(Request(source), source,
            companionSessions: [new WeeklyCompanionSlotV2(WorkoutActivityType.Yoga, Monday, false, 80m)]);
        var strengthDays = collided.AdaptedSessions
            .Where(session => session.Exercises.Count > 0).ToArray();

        Assert.DoesNotContain(strengthDays, session => session.Weekday == Monday);
        Assert.Equal([Wednesday], strengthDays.Select(session => session.Weekday).ToArray());
    }

    [Fact]
    public async Task SavedPreviewRelocatesStrengthAwayFromOverBudgetCompanionDay()
    {
        var source = Requesting(Profile(Monday, Wednesday) with
        {
            SelectedActivityTypes = new HashSet<int>
            {
                (int)General, (int)WorkoutActivityDto.RockClimbing
            },
            ActivitySessionDurationsMinutes = new Dictionary<int, int>
            {
                [(int)General] = 30,
                [(int)WorkoutActivityDto.RockClimbing] = 60
            }
        }, 2);
        var request = Request(source) with
        {
            SelectedActivityTypes = new HashSet<int>(source.SelectedActivityTypes!),
            ActivitySessionDurationsMinutes = source.ActivitySessionDurationsMinutes,
            ActivityEligibilityEvidence =
            [
                new ActivityEligibilityInputV020(WorkoutActivityDto.RockClimbing,
                    new ActivityTrainingHistoryInputV020("RockClimbing", 16, 2m, AnchorMonday.AddDays(-2), true),
                    HasRopeClimbingCompetence: true, AppropriateClimbingInstructionAvailable: true)
            ]
        };
        var response = await new WorkoutPlanningApplicationService(new(new Source(source)), null!, null!, null!, null!)
            .PreviewPlanAsync(Owner, request);

        var sessions = response.GenerationV2!.Sessions;
        Assert.Contains(sessions, session => session.ActivityTypeId == (int)WorkoutActivityType.RockClimbing &&
            session.Weekday == Monday);
        Assert.All(sessions.Where(session => session.Exercises.Count > 0),
            session => Assert.Equal(Wednesday, session.Weekday));
    }
}
