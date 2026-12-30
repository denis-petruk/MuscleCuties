using System.Globalization;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Overview;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.ViewModels.Workout;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>B09 Train contract: one ready week, one Start or Resume, safe optional states, and no session from reading.</summary>
public sealed class TrainWorkflowTests
{
    private static readonly DateOnly TodayDate = DateOnly.FromDateTime(DateTime.Today);

    [Fact]
    public async Task TrainLoadAndOpenPlanNeverCreateASession()
    {
        var occurrence = OccurrenceFor(11);
        var gateway = new ControlledGateway(_ => Task.FromResult(LocalReady(Guid.NewGuid(), occurrence)));
        var starts = new List<StartWorkoutSessionCommand>();
        var opens = new List<ReadySessionRoute>();
        var navigations = new List<string>();
        var startIntent = StartIntent(starts, opens);
        using var train = Train(FullOverview(), gateway, startIntent: startIntent, navigate: route =>
        {
            navigations.Add(route);
            return Task.CompletedTask;
        });

        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.Empty(starts);
        Assert.Empty(opens);

        var row = Assert.Single(train.TrainRows);
        await train.InspectWorkoutCommand.ExecuteAsync(row);
        Assert.Empty(starts);
        Assert.Empty(opens);

        await train.OpenPlanCommand.ExecuteAsync(null);
        Assert.Equal(["StrengthPlanGenerationPage"], navigations);
        Assert.Empty(starts);
        Assert.Empty(opens);
        Assert.Equal(occurrence, train.ReadyWorkout.OccurrenceId);
    }

    [Fact]
    public async Task The_replacement_sheet_asks_until_there_is_a_comparison_to_show()
    {
        var plan = Guid.NewGuid();
        var answer = new TaskCompletionSource<RollingPlanResolutionResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var train = Train(FullOverview(), new ControlledGateway(call =>
            call == 1 ? Task.FromResult(LocalReady(plan, OccurrenceFor(11))) : answer.Task));
        await train.LoadDataCommand.ExecuteAsync(null);

        var request = train.RequestReplacementCommand.ExecuteAsync(null);
        Assert.True(train.IsReplacementReviewVisible);
        Assert.False(train.HasReplacementProposal);
        Assert.Equal("Workout_Replace_Question", train.ReplacementTitle);

        var changed = new List<string?>();
        train.PropertyChanged += (_, change) => changed.Add(change.PropertyName);
        answer.SetResult(LocalReady(plan, OccurrenceFor(11)) with
        {
            RequiresReplacementConfirmation = true,
            Replacement = new RollingPlanReplacementDto(new(3, 26, 28), new(3, 31, 31), ["Goblet Squat"], ["Leg Press"])
        });
        await request;
        Assert.True(train.HasReplacementProposal);
        Assert.Equal("Workout_Replace_Title", train.ReplacementTitle);
        Assert.Contains(nameof(train.ReplacementTitle), changed);
    }

    [Fact]
    public async Task TrainRapidReadyTapsNeverDuplicateAStart()
    {
        var occurrence = OccurrenceFor(11);
        var gateway = new ControlledGateway(_ => Task.FromResult(LocalReady(Guid.NewGuid(), occurrence)));
        var starts = new List<StartWorkoutSessionCommand>();
        var opens = new List<ReadySessionRoute>();
        var gate = new TaskCompletionSource<ActiveWorkoutSessionSnapshot?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var startIntent = new WorkoutStartIntent(_ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(null),
            async command =>
            {
                starts.Add(command);
                return (await gate.Task)!;
            }, route => { opens.Add(route); return Task.CompletedTask; });
        using var train = Train(FullOverview(), gateway, startIntent: startIntent);
        await train.LoadDataCommand.ExecuteAsync(null);

        var first = train.ReadyPrimaryCommand.ExecuteAsync(null);
        var second = train.ReadyPrimaryCommand.ExecuteAsync(null);
        var third = train.ReadyPrimaryCommand.ExecuteAsync(null);
        gate.SetResult(new ActiveWorkoutSessionSnapshot(Guid.NewGuid(), "Session", DateTime.UtcNow,
            null, 0, 0, null, null, false, false, [], PlannedWorkoutDayId: 11)
        {
            OccurrenceId = occurrence
        });
        await Task.WhenAll(first, second, third);

        var start = Assert.Single(starts);
        Assert.Equal(occurrence, start.ReadyBinding!.OccurrenceId);
        Assert.Single(opens);
    }

    [Fact]
    public void A_week_row_leads_with_the_full_weekday_name()
    {
        var row = new WorkoutItem { DayLabel = "WED", SpokenDay = "wednesday" };

        Assert.Equal("Wednesday", row.TrainDay);
    }

    [Fact]
    public async Task TrainHeroShowsWeekDurationEquipmentReasonAndFirstMovement()
    {
        var occurrence = OccurrenceFor(11);
        var gateway = new ControlledGateway(_ => Task.FromResult(LocalReady(Guid.NewGuid(), occurrence)));
        using var train = Train(FullOverview(), gateway);
        await train.LoadDataCommand.ExecuteAsync(null);

        Assert.True(train.IsTrainReadyHero);
        Assert.False(train.IsTrainSafeState);
        Assert.False(train.IsTrainOnHold);
        Assert.True(train.ShowTrainFooter);
        Assert.Equal("Dashboard_Workout_StartWorkout", train.TrainFooterActionText);
        Assert.Equal(UiTextCatalogFormat("Workout_Bloom_TodayFormat",
            DateTime.Today.ToString("dddd", CultureInfo.CurrentCulture)), train.TrainEyebrow);
        Assert.Equal("28", train.TrainDurationValue);
        Assert.Equal("min", train.TrainDurationUnit);
        Assert.Equal("4 exercises · quads, glutes", train.TrainHeroDetails);
        // The session equipment is unknown here, so no "Equipment: ..." placeholder line is shown.
        Assert.DoesNotContain("quipment", train.TrainHeroDetails, StringComparison.Ordinal);
        var row = Assert.Single(train.TrainRows);
        Assert.Equal("Lower body", row.Title);
        Assert.Equal("Common_Today", row.TrainDay);
        Assert.Equal("Lower body", row.TrainTitle);
        Assert.Equal("28 min", row.TrainSubtitle);
        Assert.True(row.IsCurrent);
        Assert.False(train.IsTrainInProgress);
        Assert.StartsWith("Workout_Bloom_WeekCount:", train.ThisWeekCountText);
        Assert.False(train.IsTrainSafeState);
    }

    [Fact]
    public async Task SessionsWithTheSameNameAreLedByTheirDayAndReadOutWithTheirOwnExercises()
    {
        var overview = FullOverview() with
        {
            Workouts = [Entry(11, "Full body", 1), Entry(12, "Full body", 2), Entry(13, "Legs", 3)],
            Schedule =
            [
                FullOverview().Schedule[0] with
                {
                    Sessions = [.. new[] { 11, 12, 13 }.Select((day, index) =>
                        new WorkoutScheduleSessionItem(day, "STRENGTH", "Session", index + 1, false, false, false))]
                }
            ],
            ExercisePreviews =
            [
                new WorkoutDayExercisePreview(11, ["Plank", "Hack squat", "Bench press", "Row"], []),
                new WorkoutDayExercisePreview(12, ["Plank", "Hip thrust", "Pulldown"], []),
                new WorkoutDayExercisePreview(13, ["Leg press"], [])
            ]
        };
        using var train = Train(overview, new ControlledGateway(_ =>
            Task.FromResult(LocalReady(Guid.NewGuid(), OccurrenceFor(11)))));
        await train.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(["Full body", "Full body", "Legs"], train.TrainRows.Select(row => row.TrainTitle));
        Assert.All(train.TrainRows, row => Assert.Equal("28 min", row.TrainSubtitle));
        Assert.Contains("Hack squat, Bench press", train.TrainRows[0].WeekRowSpokenText, StringComparison.Ordinal);
        Assert.Contains("Hip thrust, Pulldown", train.TrainRows[1].WeekRowSpokenText, StringComparison.Ordinal);
    }

    private static WorkoutListEntry Entry(int day, string title, int order) =>
        new(day, "STRENGTH", "Monday", title, "28 min", "4 exercises", false, false, 4, 1) { DayOrder = order };

    [Fact]
    public async Task APlanOnHoldIsOneLineInsteadOfRowsThatCannotAct()
    {
        using var train = Train(FullOverview(), new ControlledGateway(_ =>
            Task.FromResult(LocalReady(Guid.NewGuid(), OccurrenceFor(11)) with { RequiresSafetyReview = true })));
        await train.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, train.ReadyWorkout.Kind);
        Assert.False(train.ShowsPlanChangeRows);
        Assert.True(train.ShowsPlanOnHoldLine);
        // The hold card already carries the action, so the line does not repeat it.
        Assert.True(train.IsTrainSafeState);
        Assert.True(train.ShowsSafetyHoldAction);
        Assert.False(train.ShowFeaturedPrimaryAction);
        Assert.False(train.ShowsPlanOnHoldAction);
    }

    [Fact]
    public async Task ARowOfAPlanOnHoldHasNoChevronAndATapGivesTheReason()
    {
        var sessions = 0;
        var refused = 0;
        using var train = Train(FullOverview(), new ControlledGateway(_ =>
            Task.FromResult(LocalReady(Guid.NewGuid(), OccurrenceFor(11)) with { RequiresSafetyReview = true })),
            openSession: _ => { sessions++; return Task.CompletedTask; });
        train.WeekRowRefused += () => refused++;
        await train.LoadDataCommand.ExecuteAsync(null);

        var row = Assert.Single(train.TrainRows);
        Assert.False(row.OpensFromWeek);
        Assert.Empty(row.WeekRowNote);
        Assert.EndsWith("28 min, Workout_Train_RowOnHold", row.WeekRowSpokenText, StringComparison.Ordinal);

        await train.OpenWeekRowCommand.ExecuteAsync(row);

        Assert.Equal((0, 1), (sessions, refused));
        Assert.Equal(train.ReadyStatusText, row.WeekRowNote);
        Assert.EndsWith(train.ReadyStatusText, row.WeekRowSpokenText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRowsFollowTheDecisionBothWays()
    {
        var blocked = true;
        var opened = new List<int>();
        using var train = Train(FullOverview(), new ControlledGateway(_ =>
            Task.FromResult(LocalReady(Guid.NewGuid(), OccurrenceFor(11)) with { RequiresSafetyReview = blocked })),
            openSession: day => { opened.Add(day); return Task.CompletedTask; });
        await train.LoadDataCommand.ExecuteAsync(null);
        await train.OpenWeekRowCommand.ExecuteAsync(train.TrainRows[0]);
        Assert.NotEmpty(train.TrainRows[0].WeekRowNote);

        blocked = false;
        await train.RefreshCommand.ExecuteAsync(null);

        var row = Assert.Single(train.TrainRows);
        Assert.True(row.OpensFromWeek);
        Assert.Empty(row.WeekRowNote);
        var weekday = DateTime.Today.ToString("dddd", CultureInfo.CurrentCulture);
        Assert.Equal($"Lower body, {weekday}, 28 min, Workout_Train_RowPlanned", row.WeekRowSpokenText, ignoreCase: true);
        await train.OpenWeekRowCommand.ExecuteAsync(row);
        Assert.Equal([11], opened);
    }

    [Fact]
    public async Task AFinishedRowOpensItsOwnRecordEvenOnHoldWithAnotherSessionLeftThatDay()
    {
        var overview = FullOverview() with
        {
            Workouts = [Entry(11, "Lower body", 1) with { IsCompleted = true }, Entry(12, "Yoga", 2)],
            Schedule =
            [
                FullOverview().Schedule[0] with
                {
                    Sessions =
                    [
                        new WorkoutScheduleSessionItem(11, "STRENGTH", "Lower body", 1, true, false, false),
                        new WorkoutScheduleSessionItem(12, "YOGA", "Yoga", 2, false, false, false)
                    ]
                }
            ]
        };
        var sessions = 0;
        var pages = new List<string>();
        using var train = Train(overview, new ControlledGateway(_ =>
            Task.FromResult(LocalReady(Guid.NewGuid(), OccurrenceFor(12)) with { RequiresSafetyReview = true })),
            navigate: route => { pages.Add(route); return Task.CompletedTask; },
            openSession: _ => { sessions++; return Task.CompletedTask; });
        await train.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal([true, false], train.TrainRows.Select(row => row.OpensFromWeek));
        await train.OpenWeekRowCommand.ExecuteAsync(train.TrainRows[0]);

        Assert.Equal(["WorkoutHistoryPage"], pages);
        Assert.Equal(0, sessions);
        Assert.Contains("Workout_Bloom_Done", train.TrainRows[0].WeekRowSpokenText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TrainWarnsAboutALoggedSymptomAndKeepsStart(bool symptomLogged)
    {
        var gateway = new ControlledGateway(_ => Task.FromResult(
            LocalReady(Guid.NewGuid(), OccurrenceFor(11)) with { SymptomNotice = symptomLogged }));
        using var train = Train(FullOverview(), gateway);
        await train.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(symptomLogged, train.ShowTrainSymptomNotice);
        Assert.True(train.ShowTrainFooter);
        Assert.StartsWith("Workout_Bloom_TodayFormat:", train.TrainEyebrow);
    }

    [Theory]
    [InlineData(new[] { 999_999, 17 }, new[] { "exercise_hack_squat" })]
    [InlineData(new[] { 1, 8, 17 }, new[] { "exercise_barbell_hip_thrust" })]
    [InlineData(new[] { 999_999 }, null)]
    [InlineData(null, null)]
    public async Task TrainRowArtComesOnlyFromTheSessionsOwnExercises(int[]? exerciseIds, string[]? expected)
    {
        var overview = FullOverview();
        overview = overview with
        {
            ExercisePreviews = [overview.ExercisePreviews[0] with { ExerciseIds = exerciseIds }]
        };
        using var train = Train(overview, new ControlledGateway(_ =>
            Task.FromResult(LocalReady(Guid.NewGuid(), OccurrenceFor(11)))));
        await train.LoadDataCommand.ExecuteAsync(null);

        var row = Assert.Single(train.TrainRows);
        Assert.Equal(expected, row.Picture?.Layers.Select(layer => layer.Name));
        Assert.Equal(expected is not null, row.HasPicture);
    }

    [Fact]
    public async Task TrainInProgressShowsResumeWithNameAndProgress()
    {
        var occurrence = OccurrenceFor(11);
        var active = new RollingPlanSession(Guid.NewGuid(), occurrence, null,
            DateTimeOffset.UtcNow.AddMinutes(12), 2);
        var gateway = new ControlledGateway(_ => Task.FromResult(LocalReady(Guid.NewGuid(), occurrence, active)));
        var starts = new List<StartWorkoutSessionCommand>();
        var opens = new List<ReadySessionRoute>();
        using var train = Train(FullOverview(), gateway, startIntent: StartIntent(starts, opens));
        await train.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(ReadyWorkoutKind.Returning, train.ReadyWorkout.Kind);
        Assert.True(train.IsTrainReadyHero);
        Assert.False(train.IsTrainOnHold);
        Assert.True(train.ShowTrainFooter);
        Assert.Equal("Workout_Overview_ResumeWorkout", train.TrainFooterActionText);
        Assert.Equal("Lower body", train.ReadySessionTitle);
        Assert.Equal("Workout_Ready_InProgress", train.ReadyStatusText);
        Assert.True(train.IsTrainInProgress);
        var row = Assert.Single(train.TrainRows);
        Assert.True(row.IsCurrent);
        Assert.Equal("Workout_Ready_InProgress · 28 min", row.TrainSubtitle);
        Assert.EndsWith("28 min, Workout_Ready_InProgress", row.WeekRowSpokenText, StringComparison.Ordinal);
        Assert.Empty(starts);
        Assert.Empty(opens);
    }

    [Fact]
    public async Task TrainOnHoldOffersResumeAndEndWithoutAStart()
    {
        var occurrence = OccurrenceFor(11);
        var active = new RollingPlanSession(Guid.NewGuid(), occurrence, null, null, 2, IsPaused: true);
        var gateway = new ControlledGateway(_ => Task.FromResult(LocalReady(Guid.NewGuid(), occurrence, active)));
        using var train = Train(FullOverview(), gateway);
        await train.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(ReadyWorkoutKind.Returning, train.ReadyWorkout.Kind);
        Assert.True(train.IsTrainOnHold);
        Assert.False(train.IsTrainReadyHero);
        Assert.False(train.IsTrainSafeState);
        Assert.False(train.ShowTrainFooter);
        Assert.True(train.CanEndHold);
        Assert.Equal("Workout_Bloom_EndAndSave", train.TrainHoldSecondaryText);
        Assert.Equal("Workout_Bloom_StartsAfter", train.TrainWeekCaption);
        Assert.Equal("Workout_Overview_ResumeWorkout", train.ReadyPrimaryActionText);
        Assert.False(train.ReadyWorkout.CanStart);
    }

    [Fact]
    public async Task AdaptedSessionStaysAHeroWithItsReason()
    {
        var occurrence = OccurrenceFor(11);
        var gateway = new ControlledGateway(_ => Task.FromResult(
            Build("Adapted", "StartSession", Guid.NewGuid(), occurrence, null) with
            {
                LocalDate = TodayDate,
                TimeZoneId = TimeZoneInfo.Local.Id
            }));
        using var train = Train(FullOverview(), gateway);
        await train.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(ReadyWorkoutKind.Adapted, train.ReadyWorkout.Kind);
        Assert.True(train.IsTrainReadyHero);
        Assert.Equal("Dashboard_Workout_StartWorkout", train.TrainFooterActionText);
        Assert.NotEqual("Workout_Bloom_TodayFormat", train.TrainEyebrow);
    }

    [Theory]
    [InlineData("Safety")]
    [InlineData("Rest")]
    [InlineData("Failure")]
    public async Task TrainOptionalStatesShowASafeActionAndNoUnsafeStart(string scenario)
    {
        var gateway = new ControlledGateway(_ => Task.FromResult(scenario switch
        {
            "Safety" => LocalReady(Guid.NewGuid(), Guid.NewGuid()) with { RequiresSafetyReview = true },
            "Rest" => Build("Rest", "Rest", Guid.NewGuid(), Guid.NewGuid(), null) with { LocalDate = TodayDate, TimeZoneId = TimeZoneInfo.Local.Id },
            _ => Failure()
        }));
        var starts = new List<StartWorkoutSessionCommand>();
        var opens = new List<ReadySessionRoute>();
        using var train = Train(FullOverview(), gateway, startIntent: StartIntent(starts, opens));
        await train.LoadDataCommand.ExecuteAsync(null);

        Assert.True(train.IsTrainSafeState);
        Assert.False(train.IsTrainReadyHero);
        Assert.False(train.IsTrainOnHold);
        Assert.False(train.ShowTrainFooter);
        Assert.False(train.ReadyWorkout.CanStart);
        if (scenario != "Rest")
        {
            Assert.True(train.ReadyHasAction);
            Assert.NotEmpty(train.TrainSafeTitle);
            await train.ReadyPrimaryCommand.ExecuteAsync(null);
        }

        Assert.Empty(starts);
        Assert.Empty(opens);
    }

    [Fact]
    public async Task TrainEmptyWeekStillShowsTheReadyCardWithoutRows()
    {
        var occurrence = OccurrenceFor(11);
        var gateway = new ControlledGateway(_ => Task.FromResult(LocalReady(Guid.NewGuid(), occurrence)));
        using var train = Train(new WorkoutOverviewResponse("Week", "", [], [], []), gateway);
        await train.LoadDataCommand.ExecuteAsync(null);

        Assert.False(train.HasThisWeekRows);
        Assert.Empty(train.TrainRows);
        Assert.Empty(train.OptionalTrainRows);
        Assert.True(train.IsTrainReadyHero);
    }

    [Fact]
    public async Task Cached_train_overview_paints_before_the_live_answer_and_shows_no_cover()
    {
        var account = Guid.Parse("44444444-4444-4444-4444-444444444444");
        using var rig = new CacheRig();
        rig.Clock.Utc = new DateTimeOffset(DateOnly.FromDateTime(DateTime.Today), new TimeOnly(12, 0), TimeSpan.Zero); // The rig counts days in UTC.
        await rig.Cache.ActivateAccountAsync(account);
        var scope = new MuscleCuties.UseCases.Features.Caching.ScreenScope(account, DateOnly.FromDateTime(DateTime.Today));
        var saved = TrainOverviewScreen(rig);
        Assert.Equal(MuscleCuties.UseCases.Features.Caching.ScreenRefreshResult.Applied, await saved.RefreshAsync(scope, _ => Task.FromResult(FullOverview())));

        // A restart: a new screen object and a live answer that is still on the way.
        var gate = new TaskCompletionSource<WorkoutOverviewResponse>();
        var train = new WorkoutViewModel(new GatedWorkoutOverview(gate), new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            overviewScreen: TrainOverviewScreen(rig),
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(account));

        var load = train.LoadDataCommand.ExecuteAsync(null);
        for (var attempt = 0; attempt < 400 && !train.HasLoadedOverview; attempt++)
            await Task.Delay(5);

        Assert.True(train.HasLoadedOverview);
        Assert.False(train.IsPageLoading);
        Assert.False(load.IsCompleted);

        gate.SetResult(FullOverview() with { PlanName = "Live plan" });
        await load;
        Assert.Equal("Live plan", train.ActivePlanName);
        Assert.False(train.IsPageLoading);
    }

    [Fact]
    public async Task Cached_train_copy_shows_the_injury_banner_and_style_offer_on_the_first_paint()
    {
        var account = Guid.Parse("44444444-4444-4444-4444-444444444444");
        using var rig = new CacheRig();
        rig.Clock.Utc = new DateTimeOffset(DateOnly.FromDateTime(DateTime.Today), new TimeOnly(12, 0), TimeSpan.Zero); // The rig counts days in UTC.
        await rig.Cache.ActivateAccountAsync(account);
        var scope = new MuscleCuties.UseCases.Features.Caching.ScreenScope(account, DateOnly.FromDateTime(DateTime.Today));
        var offer = new MuscleCuties.UseCases.Features.Workout.Planning.StrengthStyleOfferDto(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, [2]);
        var injury = new MuscleCuties.UseCases.Features.Workout.Injury.WorkoutInjuryImpactDto(
            true, "Knee: lighter legs this week", [], [], []);
        // An earlier session saved the advisories next to the overview.
        Assert.Equal(MuscleCuties.UseCases.Features.Caching.ScreenRefreshResult.Applied,
            await AdvisoryScreen(rig).RefreshAsync(scope, _ => Task.FromResult(new WorkoutAdvisoryCopy(injury, offer))));
        Assert.Equal(MuscleCuties.UseCases.Features.Caching.ScreenRefreshResult.Applied,
            await TrainOverviewScreen(rig).RefreshAsync(scope, _ => Task.FromResult(FullOverview())));

        // A restart: the overview answer is still on the way, and the advisories come from the copy.
        var gate = new TaskCompletionSource<WorkoutOverviewResponse>();
        var train = new WorkoutViewModel(new GatedWorkoutOverview(gate), new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            overviewScreen: TrainOverviewScreen(rig), advisoryScreen: AdvisoryScreen(rig),
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(account));

        var load = train.LoadDataCommand.ExecuteAsync(null);
        for (var attempt = 0; attempt < 400 && !train.HasLoadedOverview; attempt++)
            await Task.Delay(5);

        Assert.Equal("Knee: lighter legs this week", train.InjuryBannerSummary);
        Assert.True(train.HasActiveInjuries);
        Assert.True(train.HasStrengthStyleOffer);
        Assert.False(load.IsCompleted);

        gate.SetResult(FullOverview());
        await load;
        // The live advisories were unavailable in this test, so the copy stays on screen.
        Assert.Equal("Knee: lighter legs this week", train.InjuryBannerSummary);
        Assert.True(train.HasStrengthStyleOffer);
    }

    [Fact]
    public void The_injury_card_names_the_place_and_counts_only_what_is_left_out()
    {
        var train = new WorkoutViewModel(new GatedWorkoutOverview(new TaskCompletionSource<WorkoutOverviewResponse>()),
            new AdaptivePhaseContextTests.NoopInjuryUseCase())
        {
            InjuryBannerSummary = "Knee (Acute), Low back (Recovering) -- 2 exercises blocked",
            BlockedExerciseNames = ["Leg Press", "Goblet Squat"]
        };

        Assert.Equal(UiTextCatalog.Format("Workout_Injury_LookingAfterFormat", "knee, low back"), train.InjuryBannerTitle);
        Assert.Equal(UiTextCatalog.FormatPlural("Workout_Injury_LeftOut", 2), train.InjuryBannerDetail);
    }

    private static MuscleCuties.UseCases.Features.Caching.CachedScreen<WorkoutAdvisoryCopy> AdvisoryScreen(CacheRig rig) =>
        new(rig.Cache, rig.Clock, "workout-advisories", 1, dateBound: true,
            comparer: MuscleCuties.UseCases.Features.Caching.JsonValueEqualityComparer<WorkoutAdvisoryCopy>.Instance);

    private static MuscleCuties.UseCases.Features.Caching.CachedScreen<WorkoutOverviewResponse> TrainOverviewScreen(CacheRig rig) =>
        new(rig.Cache, rig.Clock, "workout-overview", 1, dateBound: true,
            comparer: MuscleCuties.UseCases.Features.Caching.JsonValueEqualityComparer<WorkoutOverviewResponse>.Instance);

    private sealed class GatedWorkoutOverview(TaskCompletionSource<WorkoutOverviewResponse> gate) : IWorkoutOverviewUseCase
    {
        public async Task<WorkoutOverviewResponse> LoadAsync(WorkoutOverviewRequest request,
            CancellationToken cancellationToken = default) => await gate.Task;

        public Task RescheduleAsync(RescheduleWorkoutDayRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Read-only check");

        public Task SetSessionOptionalAsync(SetWorkoutSessionOptionalRequest request,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("Read-only check");
    }

    private static Guid OccurrenceFor(int dayId)
    {
        var bytes = new byte[16];
        BitConverter.GetBytes(dayId).CopyTo(bytes, 0);
        return new Guid(bytes);
    }

    private static string UiTextCatalogFormat(string key, params object[] args) =>
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Format(key, args);

    private static WorkoutViewModel Train(WorkoutOverviewResponse overview, IRollingPlanGateway gateway,
        WorkoutStartIntent? startIntent = null, Func<string, Task>? navigate = null, Func<int, Task>? openSession = null)
    {
        var account = Guid.NewGuid();
        return new WorkoutViewModel(new FixedOverview(overview), new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            navigateAsync: navigate, openWorkoutSessionAsync: openSession, rollingGateway: gateway,
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(account),
            rollingContextProvider: () => Context(), startIntent: startIntent);
    }

    private static WorkoutStartIntent StartIntent(List<StartWorkoutSessionCommand> starts, List<ReadySessionRoute> opens) =>
        new(_ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(null), command =>
        {
            starts.Add(command);
            return Task.FromResult(new ActiveWorkoutSessionSnapshot(command.SessionId, "Session", DateTime.UtcNow,
                null, 0, 0, null, null, false, false, [], PlannedWorkoutDayId: command.PlannedWorkoutDayId)
            {
                OccurrenceId = command.ReadyBinding!.OccurrenceId
            });
        }, route => { opens.Add(route); return Task.CompletedTask; });

    private static WorkoutOverviewResponse FullOverview() => new(
        "Lower body plan", "", [
            new WorkoutListEntry(11, "STRENGTH", "Monday", "Lower body", "28 min",
                "4 exercises · quads, glutes", false, false, 4, 1) { DayOrder = 1 }
        ], [
            new WorkoutScheduleEntry(TodayDate, 0, "Today", "STRENGTH", "Lower body", 11, true, false, false)
            {
                Sessions = [new WorkoutScheduleSessionItem(11, "STRENGTH", "Lower body", 1, false, false, false)]
            }
        ], [
            new WorkoutDayExercisePreview(11, ["Hack squat", "Hip thrust", "Split squat", "Calf raise"],
                [new WorkoutActivitySummaryDto("STRENGTH", "Lower body", 4)])
        ]);

    private static RollingPlanGatewayContext Context(bool network = true, int? version = 1) =>
        new(network, "rolling-catalog-1", "rolling-evidence-1", true, version, "UTC");

    private static RollingPlanResolutionResponse LocalReady(Guid planId, Guid? occurrenceId,
        RollingPlanSession? activeSession = null) =>
        Build("Ready", "StartSession", planId, occurrenceId, activeSession) with
        {
            LocalDate = TodayDate,
            TimeZoneId = TimeZoneInfo.Local.Id
        };

    private static RollingPlanResolutionResponse Failure() => new(
        RollingPlanContract.Version, RollingPlanResolutionOutcome.ServiceUnavailable, "Retry",
        [RollingPlanReason.StaleEvidenceVersion], true, null, null, null, TodayDate,
        TimeZoneInfo.Local.Id, null, null, null, null, RollingPlanDiagnosticCode.StoreUnavailable)
    {
        CatalogVersion = "rolling-catalog-1",
        EvidenceFingerprint = "rolling-evidence-1",
        IsReadOnly = true,
        SessionStarted = false,
        Occurrences = [],
        LocalDate = TodayDate,
        TimeZoneId = TimeZoneInfo.Local.Id
    };

    private static RollingPlanResolutionResponse Build(string outcome, string nextAction, Guid planId,
        Guid? occurrenceId, RollingPlanSession? activeSession)
    {
        var occurrences = occurrenceId is null
            ? []
            : new[]
            {
                new RollingPlanOccurrenceDto(occurrenceId, null, TodayDate, null, null,
                    outcome == "Rest" ? "Rest" : "Strength", false, true, outcome == "Rest", false, false,
                    "Scheduled", outcome == "Rest" ? null : 3, "Keep", RollingPlanReason.PlanCurrent)
            };
        return new RollingPlanResolutionResponse(RollingPlanContract.Version, outcome, nextAction,
            [outcome == "Rest" ? RollingPlanReason.ExplicitRest : RollingPlanReason.PlanCurrent],
            outcome == "ServiceUnavailable", planId, Guid.NewGuid(), 1, TodayDate, "UTC", null, null,
            null, null,
            outcome == "Rest" ? RollingPlanDiagnosticCode.Rest : RollingPlanDiagnosticCode.Resolved)
        {
            CatalogVersion = "rolling-catalog-1",
            EvidenceFingerprint = "rolling-evidence-1",
            IsReadOnly = true,
            SessionStarted = false,
            Occurrences = occurrences,
            ActiveSession = activeSession,
            RequiresSafetyReview = outcome == "Safety"
        };
    }

    private sealed class FixedOverview(WorkoutOverviewResponse response) : IWorkoutOverviewUseCase
    {
        public Task<WorkoutOverviewResponse> LoadAsync(WorkoutOverviewRequest request,
            CancellationToken cancellationToken = default) => Task.FromResult(response);

        public Task RescheduleAsync(RescheduleWorkoutDayRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Read-only check");

        public Task SetSessionOptionalAsync(SetWorkoutSessionOptionalRequest request,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("Read-only check");
    }

    private sealed class ControlledGateway(Func<int, Task<RollingPlanResolutionResponse>> handler) : IRollingPlanGateway
    {
        private int _calls;

        public Task<RollingPlanResolutionResponse> ResolveAsync(Guid accountId, ResolveWorkoutPlanRequest request,
            CancellationToken cancellationToken = default) =>
            ResolveOrLoadCachedAsync(accountId, request,
                new RollingPlanGatewayContext(true, "rolling-catalog-1", "rolling-evidence-1", true, 1, "UTC"),
                cancellationToken);

        public Task<RollingPlanResolutionResponse> AdjustOccurrenceAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No adjustment expected.");

        public Task<RollingPlanResolutionResponse> ResolveOrLoadCachedAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, RollingPlanGatewayContext context,
            CancellationToken cancellationToken = default) => handler(Interlocked.Increment(ref _calls));
    }
}
