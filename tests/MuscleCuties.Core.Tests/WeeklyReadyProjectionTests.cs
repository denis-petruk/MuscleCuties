using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.Catalog;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFieldState;

namespace MuscleCuties.Core.Tests;

public sealed class WeeklyReadyProjectionTests
{
    private static readonly DateOnly AccountDay = new(2026, 1, 5);
    private static readonly Guid Owner = Guid.NewGuid();

    private sealed class Source(StrengthPlanPreviewSourceV020 data) : IStrengthPlanPreviewSourceV020
    {
        public Task<StrengthPlanPreviewSourceV020?> LoadAsync(Guid userId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<StrengthPlanPreviewSourceV020?>(data);
        }
    }

    private static IReadOnlySet<int> Set(params int[] values) => new HashSet<int>(values);
    private static AcceptedOccurrenceV020 StrengthOccurrence(Guid id) => new(id, nameof(WorkoutType.Strength), null);
    private static AcceptedOccurrenceV020 WalkingOccurrence(Guid id) =>
        new(id, nameof(WorkoutType.Cardio), (int)WorkoutActivityType.Walking);
    private static IReadOnlyDictionary<DateOnly, IReadOnlyList<AcceptedOccurrenceV020>> AcceptedOn(
        DateOnly day, params AcceptedOccurrenceV020[] occurrences) =>
        new Dictionary<DateOnly, IReadOnlyList<AcceptedOccurrenceV020>> { [day] = occurrences };

    private static StrengthPlanPreviewSourceV020 Fixture(IReadOnlyDictionary<int, string>? primary = null)
    {
        var definitions = StrengthTemplateCatalog.ForSchedule(2);
        var ids = Set(1, 2, 3, 4);
        MovementPattern[] patterns =
        [
            MovementPattern.SquatPattern, MovementPattern.HipHinge,
            MovementPattern.HorizontalPush, MovementPattern.HorizontalPull
        ];
        var cells = ids.Select((id, index) => new StrengthExerciseCatalogEntry("fixture",
            new(id, "review", patterns[index],
                new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight },
                new HashSet<ActivityExperience> { ActivityExperience.Beginner },
                new HashSet<ActivityDemandTag>(), true, true, new HashSet<ActivityDemandTag>(),
                new HashSet<ExerciseTimingMethod> { ExerciseTimingMethod.StraightSets }, 1,
                new HashSet<int>(), InjuryFlag.None, UnilateralDoublesTime: false), [])).ToArray();
        string[] slotIds = ["knee-dominant", "hip-dominant", "upper-push", "upper-pull"];
        IReadOnlySet<int>[] slotChoices = [Set(1), Set(2), Set(3), Set(4)];
        var floors = definitions.ToDictionary(t => t.TemplateId,
            t => new ReviewedTemplateFloorDto(t.TemplateId, 8, 4, slotIds.ToDictionary(s => s, _ => 2)));
        var memberships = definitions.SelectMany(t => slotIds.Select((slot, index) =>
                (Key: t.TemplateId + "|" + slot, Choices: slotChoices[index])))
            .ToDictionary(pair => pair.Key, pair => pair.Choices);
        var primaryMuscles = primary ?? new Dictionary<int, string>
        {
            [1] = "Quads", [2] = "Hamstrings", [3] = "Chest", [4] = "Back"
        };
        var evidence = new ReadyWorkoutEvidence(
            new(1, new(Absent), new(Absent), new(Absent), new(Absent), new(Absent), new(Absent)),
            new(AccountDay, null, Absent, Absent, null, null, new(Absent), null),
            ids, ids.ToDictionary(id => id, _ => "review"), floors.Keys.ToHashSet(), []);
        return new(UserGoal.MaintainHealth, Equipment.Bodyweight, InjuryFlag.None, false, cells,
            new Dictionary<int, int>(), ids, new Dictionary<int, int>(), new HashSet<int>(),
            ids.ToDictionary(id => id, _ => 3), primaryMuscles, memberships, new Dictionary<string, string>())
        {
            ReadyEvidence = evidence,
            BirthDate = new(1990, 1, 1),
            CurrentAccountLocalDate = AccountDay,
            AccountTimeZoneId = "America/New_York",
            ProfileTrainingExperience = TrainingExperienceLevel.Beginner,
            TemplateVolumeFloors = floors,
            MuscleContributionsByExerciseId = new Dictionary<int, IReadOnlyList<CatalogMuscleRow>>
            {
                [1] = [new CatalogMuscleRow(0, "Quads", 1m)],
                [2] = [new CatalogMuscleRow(0, "Hamstrings", 1m)],
                [3] = [new CatalogMuscleRow(0, "Chest", 1m)],
                [4] = [new CatalogMuscleRow(0, "Lats", 1m)]
            }
        };
    }

    private static Task<ReadyWorkoutPreview> Preview(StrengthPlanPreviewSourceV020 source,
        ReadyWorkoutRequest? request = null, bool supportsTimed = false) =>
        new PreviewReadyWorkoutUseCase(new Source(source)).ExecuteAsync(Owner, request ?? new(), default, supportsTimed);

    [Fact]
    public async Task Undated_pair_projects_bounded_coverage_without_invented_dates_or_identities()
    {
        var plan = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var occurrence = Guid.NewGuid();
        var source = Fixture() with
        {
            ActivePlanId = plan,
            ActiveRevisionId = revision,
            AcceptedOccurrencesByDate = AcceptedOn(AccountDay, StrengthOccurrence(occurrence))
        };
        var preview = await Preview(source);
        Assert.Equal("ViewSequence", preview.NextAction);
        Assert.Null(preview.NextPermittedDate);
        Assert.Equal(2, preview.Sessions.Count);
        Assert.All(preview.Sessions, session =>
        {
            Assert.Null(session.LocalDate);
            Assert.Null(session.AcceptedOccurrenceId);
        });
        Assert.Equal(plan, preview.SourceActivePlanId);
        Assert.Equal(revision, preview.SourceActiveRevisionId);
        Assert.False(preview.CanStart(null));
        Assert.Contains("DefaultsApplied", preview.Reasons);
        Assert.DoesNotContain("WeeklySequenceReduced", preview.Reasons);

        var coverage = Assert.IsType<WeeklyCoverageV020>(preview.WeeklyCoverage);
        var workingSets = preview.Sessions.Sum(session =>
            session.Movements.Sum(movement => movement.Sets.Count(set => set.Kind == "Working")));
        Assert.Equal(2, coverage.StrengthOccurrences);
        Assert.Equal(workingSets, coverage.PhysicalWorkingSets);
        Assert.Equal(0, coverage.UnattributedPhysicalWorkingSets);
        Assert.Equal(WorkoutPolicyV2.Version, coverage.PolicyVersion);
        var quadriceps = coverage.Regions.Single(region => region.Region == "Quadriceps");
        Assert.Equal(4m, quadriceps.DirectSets);
        Assert.Equal(2, quadriceps.MeaningfulOccurrences);
        Assert.Null(quadriceps.GapReason);
        var back = coverage.Regions.Single(region => region.Region == "Back");
        Assert.Equal(4m, back.DirectSets);
        Assert.Equal("BelowVolumeTarget", back.GapReason);
    }

    [Fact]
    public async Task Single_exposure_keeps_bounded_single_reason_and_unavailable_second_exposure()
    {
        var allInOneGroup = new Dictionary<int, string>
        {
            [1] = "G1", [2] = "G1", [3] = "G1", [4] = "G1"
        };
        var preview = await Preview(Fixture(allInOneGroup));
        Assert.Equal("Adapted", preview.Outcome);
        Assert.Equal("ViewSequence", preview.NextAction);
        Assert.Contains("WeeklySequenceReduced", preview.Reasons);
        var session = Assert.Single(preview.Sessions);
        Assert.Null(session.LocalDate);
        Assert.Null(session.AcceptedOccurrenceId);
        var coverage = Assert.IsType<WeeklyCoverageV020>(preview.WeeklyCoverage);
        Assert.Equal(1, coverage.StrengthOccurrences);
        var quadriceps = coverage.Regions.Single(region => region.Region == "Quadriceps");
        Assert.Equal(1, quadriceps.MeaningfulOccurrences);
        Assert.Equal("FewerThanTwoDeliveredOccurrences", quadriceps.GapReason);
    }

    [Fact]
    public async Task Unreviewed_catalog_credit_is_reported_without_inventing_attribution()
    {
        var source = Fixture() with { MuscleContributionsByExerciseId = null };
        var preview = await Preview(source);
        var coverage = Assert.IsType<WeeklyCoverageV020>(preview.WeeklyCoverage);
        Assert.Equal(2, coverage.StrengthOccurrences);
        Assert.True(coverage.UnattributedPhysicalWorkingSets > 0);
        Assert.Contains(coverage.Regions, region => region.GapReason == "MissingReviewedAttribution");
    }

    [Fact]
    public async Task Dated_ready_session_carries_only_the_matching_accepted_occurrence_and_revision()
    {
        var plan = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var occurrence = Guid.NewGuid();
        var source = Fixture() with
        {
            ActivePlanId = plan,
            ActiveRevisionId = revision,
            AcceptedOccurrencesByDate = AcceptedOn(AccountDay, StrengthOccurrence(occurrence))
        };
        var request = new ReadyWorkoutRequest(Weekdays: [DayOfWeek.Monday],
            Goal: nameof(UserGoal.MaintainHealth), Equipment: nameof(Equipment.Bodyweight), ActivityIds: [8]);
        var preview = await Preview(source, request);
        Assert.True(preview.Outcome is "Ready" or "Adapted", string.Join(",", preview.Reasons));
        Assert.Equal("StartSession", preview.NextAction);
        Assert.Equal(AccountDay, preview.NextPermittedDate);
        var session = Assert.Single(preview.Sessions);
        Assert.Equal(AccountDay, session.LocalDate);
        Assert.Equal(occurrence, session.AcceptedOccurrenceId);
        Assert.Equal(plan, preview.SourceActivePlanId);
        Assert.Equal(revision, preview.SourceActiveRevisionId);
        Assert.True(preview.CanStart(null));
        var coverage = Assert.IsType<WeeklyCoverageV020>(preview.WeeklyCoverage);
        Assert.Equal(1, coverage.StrengthOccurrences);
        var quadriceps = coverage.Regions.Single(region => region.Region == "Quadriceps");
        Assert.Equal("FewerThanTwoDeliveredOccurrences", quadriceps.GapReason);

        var differentDay = source with
        {
            AcceptedOccurrencesByDate = AcceptedOn(AccountDay.AddDays(1), StrengthOccurrence(occurrence))
        };
        var unmatched = await Preview(differentDay, request);
        var unmatchedSession = Assert.Single(unmatched.Sessions);
        Assert.Equal(AccountDay, unmatchedSession.LocalDate);
        Assert.Null(unmatchedSession.AcceptedOccurrenceId);
        Assert.Equal(plan, unmatched.SourceActivePlanId);
        Assert.Equal(revision, unmatched.SourceActiveRevisionId);

        var withoutRevision = source with { ActiveRevisionId = null };
        var legacy = await Preview(withoutRevision, request);
        var legacySession = Assert.Single(legacy.Sessions);
        Assert.Equal(occurrence, legacySession.AcceptedOccurrenceId);
        Assert.Equal(plan, legacy.SourceActivePlanId);
        Assert.Null(legacy.SourceActiveRevisionId);
    }

    [Fact]
    public async Task Accepted_occurrence_must_match_session_kind_and_be_unique_on_the_day()
    {
        var plan = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var strengthOccurrence = Guid.NewGuid();
        var walkingOccurrence = Guid.NewGuid();
        var request = new ReadyWorkoutRequest(Weekdays: [DayOfWeek.Monday],
            Goal: nameof(UserGoal.MaintainHealth), Equipment: nameof(Equipment.Bodyweight), ActivityIds: [8]);
        var baseSource = Fixture() with { ActivePlanId = plan, ActiveRevisionId = revision };
        var cardioOnly = baseSource with
        {
            AcceptedOccurrencesByDate = AcceptedOn(AccountDay, WalkingOccurrence(walkingOccurrence))
        };
        var cardioPreview = await Preview(cardioOnly, request);
        Assert.Equal("StartSession", cardioPreview.NextAction);
        Assert.Null(Assert.Single(cardioPreview.Sessions).AcceptedOccurrenceId);
        Assert.Equal(plan, cardioPreview.SourceActivePlanId);

        var duplicateStrength = baseSource with
        {
            AcceptedOccurrencesByDate = AcceptedOn(AccountDay,
                StrengthOccurrence(Guid.NewGuid()), StrengthOccurrence(Guid.NewGuid()))
        };
        var duplicatePreview = await Preview(duplicateStrength, request);
        Assert.Null(Assert.Single(duplicatePreview.Sessions).AcceptedOccurrenceId);

        var mixed = baseSource with
        {
            AcceptedOccurrencesByDate = AcceptedOn(AccountDay,
                WalkingOccurrence(walkingOccurrence), StrengthOccurrence(strengthOccurrence))
        };
        var mixedPreview = await Preview(mixed, request);
        Assert.Equal(strengthOccurrence, Assert.Single(mixedPreview.Sessions).AcceptedOccurrenceId);

        var fixture = Fixture();
        var walkingSource = fixture with
        {
            ReadyEvidence = fixture.ReadyEvidence! with
            {
                Profile = fixture.ReadyEvidence.Profile with
                {
                    Activities = new ReadyField<IReadOnlySet<WorkoutActivityType>>(Present,
                        new HashSet<WorkoutActivityType> { WorkoutActivityType.Walking })
                }
            },
            ActivePlanId = plan,
            ActiveRevisionId = revision,
            AcceptedOccurrencesByDate = AcceptedOn(AccountDay,
                StrengthOccurrence(strengthOccurrence), WalkingOccurrence(walkingOccurrence))
        };
        var walkingRequest = new ReadyWorkoutRequest(Weekdays: [DayOfWeek.Monday]);
        var walkingPreview = await Preview(walkingSource, walkingRequest, supportsTimed: true);
        Assert.Equal(walkingOccurrence, Assert.Single(walkingPreview.Sessions).AcceptedOccurrenceId);

        var duplicateWalking = walkingSource with
        {
            AcceptedOccurrencesByDate = AcceptedOn(AccountDay,
                WalkingOccurrence(Guid.NewGuid()), WalkingOccurrence(Guid.NewGuid()),
                StrengthOccurrence(strengthOccurrence))
        };
        var duplicateWalkingPreview = await Preview(duplicateWalking, walkingRequest, supportsTimed: true);
        Assert.Null(Assert.Single(duplicateWalkingPreview.Sessions).AcceptedOccurrenceId);
    }

    [Fact]
    public async Task Timed_walking_has_no_strength_coverage_summary_and_carries_accepted_date_identity()
    {
        var plan = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var strengthOccurrence = Guid.NewGuid();
        var occurrence = Guid.NewGuid();
        var baseSource = Fixture();
        var walkingSource = baseSource with
        {
            ReadyEvidence = baseSource.ReadyEvidence! with
            {
                Profile = baseSource.ReadyEvidence.Profile with
                {
                    Activities = new ReadyField<IReadOnlySet<WorkoutActivityType>>(Present,
                        new HashSet<WorkoutActivityType> { WorkoutActivityType.Walking })
                }
            },
            ActivePlanId = plan,
            ActiveRevisionId = revision,
            AcceptedOccurrencesByDate = AcceptedOn(AccountDay,
                StrengthOccurrence(strengthOccurrence), WalkingOccurrence(occurrence))
        };
        var preview = await Preview(walkingSource, new ReadyWorkoutRequest(Weekdays: [DayOfWeek.Monday]), supportsTimed: true);
        Assert.Equal("StartSession", preview.NextAction);
        var session = Assert.Single(preview.Sessions);
        Assert.NotNull(session.TimedActivity);
        Assert.Equal(AccountDay, session.LocalDate);
        Assert.Equal(occurrence, session.AcceptedOccurrenceId);
        Assert.Null(preview.WeeklyCoverage);
        Assert.Equal(plan, preview.SourceActivePlanId);
        Assert.Equal(revision, preview.SourceActiveRevisionId);
    }

    [Fact]
    public async Task No_accepted_plan_keeps_optional_identity_and_summary_absent_when_unavailable()
    {
        var preview = await Preview(Fixture(), new ReadyWorkoutRequest(ExcludedExerciseIds: [1, 2, 3, 4]));
        Assert.Equal("NoFit", preview.Outcome);
        Assert.Empty(preview.Sessions);
        Assert.Null(preview.WeeklyCoverage);
        Assert.Null(preview.SourceActivePlanId);
        Assert.Null(preview.SourceActiveRevisionId);
        Assert.False(preview.CanStart(null));
    }
}
