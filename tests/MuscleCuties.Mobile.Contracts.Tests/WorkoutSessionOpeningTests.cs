using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Overview;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UseCases.Features.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using Xunit;
using ActiveWorkoutSessionSnapshot = MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The session page opens with the workout this phone already knows and stays usable while the start request is
/// still out. A late answer may only fill what the person has not touched.</summary>
public sealed class WorkoutSessionOpeningTests
{
    private const int Day = 17;
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Occurrence = Guid.Parse("00000011-0000-0000-0000-000000000000");

    [Fact]
    public async Task First_frame_shows_the_known_workout_while_the_start_answer_is_still_out()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();

        var opening = world.OpenStarted(page);

        Assert.True(page.IsSessionBodyReady);
        Assert.True(page.IsExerciseFlow);
        Assert.True(page.CanInteract);
        Assert.False(page.IsBusy);
        Assert.Equal("Squat", page.CurrentExercise!.Name);
        Assert.Equal(3, page.TotalExercisesInActivity);
        Assert.Equal("20", page.CurrentExercise.Sets[0].WeightInput);
        Assert.False(opening.IsCompleted);

        world.Release();
        await opening;
        Assert.Equal(world.Route.SessionId, page.PlannedSessionId);
        Assert.Equal(1, world.Session.ResumeCalls);
        Assert.False(page.HasError);
    }

    [Fact]
    public async Task Late_answer_fills_only_untouched_values_and_keeps_everything_entered()
    {
        var world = await World.CreateAsync();
        world.Session.Detail = world.Session.Detail with
        {
            Title = "Lower body, updated",
            Exercises = world.Session.Detail.Exercises.Select(row => row with
            {
                TargetText = "updated", Sets = row.Sets.Select(set => set with { WeightKg = 55, RepsCompleted = 5 }).ToArray()
            }).ToArray()
        };
        using var page = world.Page();
        var opening = world.OpenStarted(page);

        var squat = page.CurrentExercise!;
        squat.Sets[0].WeightInput = "42.5";
        squat.Sets[0].RepsInput = "7";
        await page.StartRestTimerAsync(90);
        page.JumpToExerciseCommand.Execute(1);
        page.CurrentExercise!.AddSet();
        await page.StartRestTimerAsync(60);
        var hinge = page.CurrentExercise;

        world.Release();
        await opening;

        Assert.Equal("Lower body, updated", page.DayTitle);
        // Touched rows stay the very same objects, with the entered values.
        Assert.Same(hinge, page.CurrentExercise);
        Assert.Equal(1, page.CurrentExerciseIndex);
        Assert.Equal(3, hinge.Sets.Count);
        Assert.True(page.IsRestTimerVisible);
        Assert.True(page.IsRestTimerRunning);
        var rows = page.SelectedActivity!.Exercises;
        Assert.Same(squat, rows[0]);
        Assert.Equal("42.5", squat.Sets[0].WeightInput);
        Assert.Equal("7", squat.Sets[0].RepsInput);
        // The untouched set of a touched exercise and the untouched exercise take the server's values.
        Assert.Equal("55", squat.Sets[1].WeightInput);
        Assert.False(squat.Sets[1].WasEdited);
        Assert.Equal("55", rows[2].Sets[0].WeightInput);
        Assert.Equal("updated", rows[2].TargetText);
    }

    [Fact]
    public async Task A_confirmed_start_makes_Train_and_Today_read_the_workout_again_while_the_page_is_still_open()
    {
        var world = await World.CreateAsync();
        var adjusted = 0;
        using var page = world.Page(planAdjusted: () => { adjusted++; return Task.CompletedTask; });
        var opening = world.OpenStarted(page);
        Assert.Equal(0, adjusted);

        world.Release();
        await opening;

        Assert.Equal(1, adjusted);
    }

    [Fact]
    public async Task A_pause_during_the_start_request_survives_the_answer_and_starts_no_clock()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);

        await page.PauseWorkoutCommand.ExecuteAsync(null);
        Assert.True(page.IsSessionPaused);

        world.Release();
        await opening;
        Assert.True(page.IsSessionPaused);
        Assert.Equal(0, world.Session.ResumeCalls);

        await page.ResumeSessionCommand.ExecuteAsync(null);
        Assert.False(page.IsSessionPaused);
        Assert.Equal(1, world.Session.ResumeCalls);
    }

    [Fact]
    public async Task App_background_during_the_start_request_keeps_the_page_paused()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        await page.SuspendForAppBackgroundAsync();

        world.Release();
        await opening;

        Assert.True(page.IsSessionPaused);
        Assert.Equal(0, world.Session.ResumeCalls);
    }

    [Fact]
    public async Task A_checkpoint_never_counts_the_same_seconds_twice_on_the_clock()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;
        var running = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(3100);
        await page.CheckpointTimingAsync(pause: false);
        world.Session.HeldPause = new();

        var suspended = page.SuspendForAppBackgroundAsync();

        // Ten confirmed minutes plus the seconds that really passed, before the server answers the pause.
        var shown = TimeSpan.ParseExact(page.PausedElapsedText, @"mm\:ss", null).TotalSeconds;
        Assert.InRange(shown, 603, 600 + Math.Ceiling(running.Elapsed.TotalSeconds) + 1);
        world.Session.HeldPause.SetResult(world.Session.Active());
        await suspended;
    }

    [Fact]
    public async Task Values_typed_in_a_workout_started_from_its_introduction_survive_a_restart()
    {
        var world = await World.CreateAsync();
        world.Session.Existing = false;
        var drafts = new Drafts();
        using (var first = world.Page(drafts))
        {
            await first.LoadSession(Day);
            Assert.True(first.IsActivityIntro);
            await first.StartActivityCommand.ExecuteAsync(null);
            Assert.True(first.IsExerciseFlow);
            first.CurrentExercise!.Sets[0].WeightInput = "42.5";
        }
        world.Session.Existing = true;

        using var next = world.Page(drafts);
        await next.LoadSession(Day, readyRoute: world.Route);

        Assert.True(next.IsSessionRunning);
        Assert.Equal("42.5", next.CurrentExercise!.Sets[0].WeightInput);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_completed_set_survives_an_app_kill_and_is_saved_with_the_rest(bool elsewhere)
    {
        var world = await World.CreateAsync();
        var drafts = new Drafts();
        using (var first = world.Page(drafts))
        {
            await first.LoadSession(Day, readyRoute: world.Route);
            await first.ResumeSessionCommand.ExecuteAsync(null);
            first.CurrentExercise!.Sets[0].WeightInput = "42.5";
            await first.TapAsync(world.Clock);
            if (elsewhere) first.JumpToExerciseCommand.Execute(1);
        }

        using var next = world.Page(drafts);
        await next.LoadSession(Day, readyRoute: world.Route);
        await next.ResumeSessionCommand.ExecuteAsync(null);
        if (elsewhere) next.JumpToExerciseCommand.Execute(0);

        var sets = next.CurrentExercise!.Sets;
        Assert.Equal([true, false], sets.Select(set => set.IsCompleted));
        Assert.Same(sets[1], next.ActiveSet);
        Assert.Equal("42.5", sets[1].WeightInput);
        await next.TapAsync(world.Clock);
        Assert.Equal([42.5m, 42.5m], Assert.Single(Assert.Single(world.Session.Saves).Exercises!).ObservedSets!.Select(set => set.LoadKg));
    }

    [Fact]
    public async Task Sets_done_before_pain_survive_an_app_kill_without_opening_the_movement_again()
    {
        var world = await World.CreateAsync();
        var drafts = new Drafts();
        using (var first = world.Page(drafts))
        {
            await first.LoadSession(Day, readyRoute: world.Route);
            await first.ResumeSessionCommand.ExecuteAsync(null);
            await first.TapAsync(world.Clock);
            await first.ReportPainCommand.ExecuteAsync(null);
        }

        using var next = world.Page(drafts);
        await next.LoadSession(Day, readyRoute: world.Route);

        Assert.Equal("Hinge", next.CurrentExercise!.Name);
        next.AbandonPlannedSession();
        Assert.Equal("1", next.StopSetsText);
    }

    [Fact]
    public async Task A_checkpoint_from_an_older_version_still_opens_with_no_set_done()
    {
        var world = await World.CreateAsync();
        var drafts = new Drafts();
        using (var first = world.Page(drafts))
        {
            await first.LoadSession(Day, readyRoute: world.Route);
            await first.ResumeSessionCommand.ExecuteAsync(null);
            first.CurrentExercise!.Sets[0].WeightInput = "42.5";
        }
        drafts.Rewrite(value => System.Text.RegularExpressions.Regex.Replace(value, ",\"Done\":false,\"Typed\":(true|false),\"ZeroGiven\":(true|false)", ""));

        using var next = world.Page(drafts);
        await next.LoadSession(Day, readyRoute: world.Route);

        var set = next.CurrentExercise!.Sets[0];
        Assert.Equal(("42.5", false, true), (set.WeightInput, set.IsCompleted, set.ValuesWereTyped));
    }

    [Fact]
    public async Task A_lost_connection_during_a_set_never_moves_the_page()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;
        page.CurrentExercise!.Sets[0].WeightInput = "42.5";
        world.Session.TimingFailure = new HttpRequestException("offline");

        Assert.True(await page.KeepTimeAsync());

        Assert.True(page.IsExerciseFlow);
        Assert.False(page.IsSessionPaused);
        Assert.Equal("42.5", page.CurrentExercise!.Sets[0].WeightInput);
        Assert.Equal("Workout_Session_ConnectionRetry", page.ErrorText);

        world.Session.TimingFailure = null;
        Assert.True(await page.KeepTimeAsync());
        Assert.Equal(string.Empty, page.ErrorText);
        Assert.Equal(1, world.Session.ResumeCalls);
    }

    [Fact]
    public async Task A_long_outage_opens_a_new_timing_interval_and_keeps_the_set_on_screen()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;
        world.Session.TimingFailure = new WorkoutTimingIntervalExpiredException();
        Assert.True(await page.KeepTimeAsync());
        world.Session.TimingFailure = null;

        await page.KeepTimeAsync();

        Assert.True(page.IsExerciseFlow);
        Assert.False(page.IsSessionPaused);
        Assert.Equal(2, world.Session.ResumeCalls);
    }

    [Fact]
    public async Task The_promised_rest_runs_between_exercises_and_none_is_promised_before_the_last_set()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;

        for (var exercise = 0; exercise < 2; exercise++)
        {
            page.CurrentExercise!.Sets[0].WeightInput = "30";
            await page.CompleteSetsBeforeLastAsync(world.Clock);
            await page.StopRestTimerCommand.ExecuteAsync(null);
            Assert.True(page.ShowsRestPromise);
            // One caption names the rest and what follows it; no second row repeats the next exercise.
            Assert.StartsWith("Workout_Bloom_LiveRestThenFormat:", page.LiveRestAfterSetText, StringComparison.Ordinal);
            Assert.EndsWith(exercise == 0 ? "Hinge" : "Calf raise", page.LiveRestAfterSetText, StringComparison.Ordinal);
            await page.NextExerciseCommand.ExecuteAsync(null);
            Assert.True(page.IsRestTimerVisible);
            Assert.True(page.IsRestTimerRunning);
            Assert.InRange(page.RestTimerRemainingSeconds, 88, 90);
            Assert.False(page.ShowsRestPromise);
            await page.AddRestTimerSecondsCommand.ExecuteAsync(15);
            Assert.InRange(page.RestTimerRemainingSeconds, 103, 105);
            await page.StopRestTimerCommand.ExecuteAsync(null);
        }

        Assert.Equal("Calf raise", page.CurrentExercise!.Name);
        page.CurrentExercise.Sets[0].WeightInput = "30";
        await page.CompleteSetsBeforeLastAsync(world.Clock);
        Assert.False(page.ShowsRestPromise);
        Assert.Empty(page.LiveRestAfterSetText);
        await page.NextExerciseCommand.ExecuteAsync(null);
        Assert.False(page.IsRestTimerVisible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_rest_begins_with_the_tap_and_the_save_runs_behind_it(bool fails)
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;
        page.CurrentExercise!.Sets[0].WeightInput = "30";
        await page.CompleteSetsBeforeLastAsync(world.Clock);
        await page.StopRestTimerCommand.ExecuteAsync(null);
        world.Session.HeldSave = new TaskCompletionSource();

        var save = page.NextExerciseCommand.ExecuteAsync(null);
        Assert.True(page.IsRestTimerRunning);
        Assert.Equal("Squat", page.CurrentExercise.Name);
        // The button keeps its look: it stays enabled and a further tap sends nothing.
        Assert.True(page.NextExerciseCommand.CanExecute(null));
        await page.NextExerciseCommand.ExecuteAsync(null);
        Assert.Single(world.Session.Saves);
        Assert.False(page.HasSlowActionText);
        await page.AddRestTimerSecondsCommand.ExecuteAsync(15);

        if (fails)
        {
            world.Session.HeldSave.SetException(new HttpRequestException("offline"));
            await save;
            Assert.Equal("Squat", page.CurrentExercise.Name);
            Assert.NotEmpty(page.ErrorText);
            world.Session.HeldSave = null;
            await page.NextExerciseCommand.ExecuteAsync(null);
        }
        else
        {
            world.Session.HeldSave.SetResult();
            await save;
        }
        Assert.Equal("Hinge", page.CurrentExercise!.Name);
        Assert.True(page.IsRestTimerRunning);
        Assert.InRange(page.RestTimerRemainingSeconds, 102, 105);
    }

    [Fact]
    public async Task Only_a_save_that_takes_long_is_named_and_the_name_leaves_with_it()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;
        page.CurrentExercise!.Sets[0].WeightInput = "30";
        await page.CompleteSetsBeforeLastAsync(world.Clock);
        world.Session.HeldSave = new TaskCompletionSource();
        var save = page.NextExerciseCommand.ExecuteAsync(null);
        await Task.Delay(300);
        Assert.False(page.HasSlowActionText);
        await Task.Delay(1700);
        Assert.Equal("Workout_Session_ButtonSaving", page.SlowActionText);
        world.Session.HeldSave.SetResult();
        await save;
        Assert.False(page.HasSlowActionText);
    }

    [Fact]
    public async Task The_milestone_note_leaves_by_itself()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;
        page.CurrentExercise!.Sets[0].WeightInput = "30";
        await page.CompleteExerciseAsync(world.Clock);

        Assert.True(page.HasCelebration);
        for (var attempt = 0; attempt < 100 && page.HasCelebration; attempt++) await Task.Delay(50);
        Assert.False(page.HasCelebration);
    }

    [Theory]
    [InlineData("PullUpBar", 0, true)]
    [InlineData("None", 0, true)]
    [InlineData("PullUpBar", 5, false)]
    [InlineData("Dumbbell", 0, false)]
    [InlineData("PullUpBar,Machines", 0, false)]
    public void A_bodyweight_exercise_asks_for_no_load_until_one_is_added(string kit, double load, bool offersWeight)
    {
        var row = Row(21, 4, "Pull-Up") with
        {
            InspectionEquipment = kit, RequiresInitialCalibration = true,
            Sets = [new(1, load, 8, null, false, 90) { IsObserved = load > 0 }],
            RecommendationCode = "Workout_Recommendation_StartingWeight", RecommendationText = "Start light"
        };
        var item = WorkoutSessionPresentationMapper.MapActivities(Detail() with { Exercises = [row] }).SelectMany(a => a.Exercises).First();

        Assert.Equal(offersWeight, item.OffersAddedWeight);
        Assert.Equal(!offersWeight, item.Sets[0].ShowWeight);
        if (kit is "PullUpBar" or "None")
        {
            Assert.Empty(item.CalibrationPromptText);
            Assert.False(item.HasRecommendationText);
        }
        item.HasAddedWeight = true;
        Assert.False(item.OffersAddedWeight);
        Assert.True(item.Sets[0].ShowWeight);
    }

    [Fact]
    public async Task A_workout_finished_today_keeps_a_card_with_the_next_session_and_its_real_day()
    {
        var world = await World.CreateAsync();
        world.Session.History.Add(new(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow));
        var train = new WorkoutViewModel(new EarlyWeek(), new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            sessionActions: world.Session, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(Owner),
            overviewScreen: new CachedScreen<WorkoutOverviewResponse>(new TestSnapshotCache(), TimeProvider.System,
                "workout-overview", 1, dateBound: true,
                comparer: JsonValueEqualityComparer<WorkoutOverviewResponse>.Instance));
        await train.LoadDataCommand.ExecuteAsync(null);
        for (var attempt = 0; attempt < 400 && !train.IsTrainDoneToday; attempt++) await Task.Delay(5);

        Assert.True(train.IsTrainDoneToday);
        Assert.False(train.IsTrainReadyHero);
        Assert.False(train.IsTrainSafeState);
        Assert.Contains("18 min", train.TrainDoneDetails, StringComparison.Ordinal);
        Assert.Contains(DateTime.Today.AddDays(1).ToString("dddd", System.Globalization.CultureInfo.CurrentCulture), train.TrainDoneNext, StringComparison.Ordinal);
        Assert.Equal("Common_Today", train.TrainRows[0].TrainDay);
        Assert.False(train.TrainRows[0].IsCurrent);
        Assert.Equal(DateTime.Today.AddDays(1).ToString("dddd", System.Globalization.CultureInfo.CurrentCulture), train.TrainRows[1].TrainDay);
        Assert.False(train.TrainRows[0].ShowTrainDivider);
        Assert.True(train.TrainRows[1].ShowTrainDivider);
    }

    [Fact]
    public async Task The_done_card_says_what_was_done_and_not_what_was_planned()
    {
        var world = await World.CreateAsync();
        var finished = Guid.NewGuid();
        world.Session.History.Add(new(finished, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow));
        ActiveExerciseSetSnapshot Set(int number) => new(Guid.NewGuid(), "squat", "Squat", number, 20m, 8, null, false, 60, DateTime.UtcNow);
        var train = new WorkoutViewModel(new EarlyWeek(), new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            sessionActions: world.Session, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(Owner),
            overviewScreen: new CachedScreen<WorkoutOverviewResponse>(new TestSnapshotCache(), TimeProvider.System,
                "workout-overview", 1, dateBound: true,
                comparer: JsonValueEqualityComparer<WorkoutOverviewResponse>.Instance),
            readSessionAsync: id => Task.FromResult<ActiveWorkoutSessionSnapshot?>(id != finished ? null
                : world.Session.Active() with { SessionId = id, IsCompleted = true, TotalDurationSeconds = 120, Sets = [Set(1), Set(2)] }));
        await train.LoadDataCommand.ExecuteAsync(null);
        for (var attempt = 0; attempt < 400 && train.TrainDoneDetails.Length == 0; attempt++) await Task.Delay(5);

        Assert.True(train.IsTrainDoneToday);
        Assert.DoesNotContain("18 min", train.TrainDoneDetails, StringComparison.Ordinal);
        Assert.StartsWith(DisplayFormat.CompletedWorkoutDuration(120) + " · 1\u00A0", train.TrainDoneDetails, StringComparison.Ordinal);
        // The week row of the finished session says the same; the open one keeps its plan.
        Assert.EndsWith(" · " + DisplayFormat.CompletedWorkoutDuration(120), train.TrainRows[0].TrainSubtitle, StringComparison.Ordinal);
        Assert.Contains(DisplayFormat.CompletedWorkoutDuration(120), train.TrainRows[0].WeekRowSpokenText, StringComparison.Ordinal);
        Assert.Equal("20 min", train.TrainRows[1].TrainSubtitle);
    }

    [Fact]
    public async Task A_finished_row_of_an_earlier_day_says_its_real_length_and_none_until_it_is_read()
    {
        var world = await World.CreateAsync();
        var finished = Guid.NewGuid();
        world.Session.History.Add(new(finished, DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(-2)));
        var answer = new TaskCompletionSource<ActiveWorkoutSessionSnapshot?>();
        var train = new WorkoutViewModel(new EarlyWeek(), new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            sessionActions: world.Session, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(Owner),
            overviewScreen: new CachedScreen<WorkoutOverviewResponse>(new TestSnapshotCache(), TimeProvider.System,
                "workout-overview", 1, dateBound: true,
                comparer: JsonValueEqualityComparer<WorkoutOverviewResponse>.Instance),
            readSessionAsync: _ => answer.Task);
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.DoesNotContain("18 min", train.TrainRows[0].TrainSubtitle, StringComparison.Ordinal);

        answer.SetResult(world.Session.Active() with { SessionId = finished, IsCompleted = true, TotalDurationSeconds = 660, Sets = [] });
        var real = DisplayFormat.CompletedWorkoutDuration(660);
        for (var attempt = 0; attempt < 400 && !train.TrainRows[0].TrainSubtitle.EndsWith(real, StringComparison.Ordinal); attempt++) await Task.Delay(5);
        Assert.EndsWith(" · " + real, train.TrainRows[0].TrainSubtitle, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hold_after_todays_workout_keeps_the_finished_day_and_is_one_line_below_it()
    {
        var world = await World.CreateAsync();
        world.Session.History.Add(new(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow));
        var train = new WorkoutViewModel(new EarlyWeek(), new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            sessionActions: world.Session, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(Owner),
            overviewScreen: new CachedScreen<WorkoutOverviewResponse>(new TestSnapshotCache(), TimeProvider.System,
                "workout-overview", 1, dateBound: true,
                comparer: JsonValueEqualityComparer<WorkoutOverviewResponse>.Instance));
        await train.LoadDataCommand.ExecuteAsync(null);
        for (var attempt = 0; attempt < 400 && !train.IsTrainDoneToday; attempt++) await Task.Delay(5);

        train.ReadyWorkout = ReadyWorkoutState.Preparing() with
        {
            Kind = ReadyWorkoutKind.SafetyBlocked, PrimaryAction = "ReviewSafety"
        };

        Assert.True(train.IsTrainDoneToday);
        Assert.False(train.IsTrainSafeState);
        Assert.False(train.ShowFeaturedPrimaryAction);
    }

    /// <summary>Today is a rest day and the session planned for another day is already finished.</summary>
    private sealed class EarlyWeek : IWorkoutOverviewUseCase
    {
        public Task<WorkoutOverviewResponse> LoadAsync(WorkoutOverviewRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkoutOverviewResponse("Plan", "", [
                new WorkoutListEntry(Day, "STRENGTH", "Planned", "Full body", "18 min", "4 exercises", false, true, 4, 1) { DayOrder = 1 },
                new WorkoutListEntry(Day + 1, "STRENGTH", "Next", "Legs", "20 min", "4 exercises", false, false, 4, 1) { DayOrder = 2 }
            ], [
                new WorkoutScheduleEntry(DateOnly.FromDateTime(DateTime.Today), 0, "Planned", "STRENGTH", "Full body", Day, true, false, true),
                new WorkoutScheduleEntry(DateOnly.FromDateTime(DateTime.Today.AddDays(1)), 0, "Next", "STRENGTH", "Legs", Day + 1, false, false, false)
            ], []));
        public Task RescheduleAsync(RescheduleWorkoutDayRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetSessionOptionalAsync(SetWorkoutSessionOptionalRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Complete_set_waits_for_the_start_answer_and_then_sends_the_entered_values_once()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        page.CurrentExercise!.Sets[0].WeightInput = "42.5";
        await page.CompleteSetsBeforeLastAsync(world.Clock);

        var save = page.NextExerciseCommand.ExecuteAsync(null);
        Assert.False(save.IsCompleted);
        Assert.Empty(world.Session.Saves);
        Assert.True(page.NextExerciseCommand.IsRunning);
        Assert.True(page.CanInteract);

        world.Release();
        await opening;
        await save;

        var saved = Assert.Single(world.Session.Saves);
        Assert.Equal(world.Route.SessionId, saved.PlannedSessionId);
        Assert.Contains(Assert.Single(saved.Exercises!).ObservedSets!, set => set.LoadKg == 42.5m);
        Assert.Equal("Hinge", page.CurrentExercise!.Name);
    }

    [Theory]
    [InlineData(WorkoutSessionStartBlockCode.PrescriptionChanged, "Workout_Session_StartPrescriptionChanged")]
    [InlineData(WorkoutSessionStartBlockCode.SafetyReviewRequired, "Workout_Session_StartSafetyReview")]
    public async Task A_refused_start_replaces_the_page_with_its_reason_and_keeps_the_entered_values(string code, string text)
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        var squat = page.CurrentExercise!;
        squat.Sets[0].WeightInput = "42.5";
        var waiting = page.NextExerciseCommand.ExecuteAsync(null);

        world.Start.SetException(new WorkoutSessionStartBlockedException(code));
        await opening;
        await waiting;

        Assert.True(page.IsSessionUnavailable);
        Assert.False(page.IsExerciseFlow);
        Assert.False(page.ShowActivityIntro);
        Assert.Equal(text, page.ErrorText);
        Assert.Empty(world.Session.Saves);
        Assert.Equal(0, world.Session.ResumeCalls);
        Assert.Null(page.PlannedSessionId);
        Assert.Same(squat, page.SelectedActivity!.Exercises[0]);
        Assert.Equal("42.5", squat.Sets[0].WeightInput);
    }

    [Fact]
    public async Task An_outage_keeps_the_page_and_the_next_write_repeats_the_same_start()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        page.CurrentExercise!.Sets[0].WeightInput = "42.5";
        world.Start.SetException(new HttpRequestException("offline"));
        await opening;

        Assert.True(page.IsExerciseFlow);
        Assert.False(page.IsSessionUnavailable);
        Assert.Equal("Ui_Common_Error_Offline", page.ErrorText);
        Assert.Equal("42.5", page.CurrentExercise.Sets[0].WeightInput);

        world.Release();
        await page.CompleteExerciseAsync(world.Clock);
        Assert.Equal(2, world.StartRequests);
        Assert.Single(world.Session.Saves);
        Assert.Equal(world.Route.SessionId, page.PlannedSessionId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resume_from_today_or_train_goes_straight_into_the_exercise_with_the_clock_running(bool painted)
    {
        var world = await World.CreateAsync();
        if (painted) await world.Copies.KeepActiveAsync(new ActiveWorkoutCopy(world.Route, DateTime.UtcNow.AddMinutes(-20), 600, Detail()));
        using var page = world.Page();
        var pausedSeen = false;
        page.PropertyChanged += (_, change) => pausedSeen |= page.IsSessionPaused && page.IsSessionBodyReady &&
            change.PropertyName == nameof(page.IsSessionPaused);

        await page.LoadSession(Day, readyRoute: world.Route);

        Assert.True(page.IsSessionRunning);
        Assert.False(pausedSeen);
        Assert.Equal(1, world.Session.ResumeCalls);
        Assert.Empty(page.ErrorText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_workout_paused_by_pain_never_resumes_by_itself(bool painted)
    {
        var world = await World.CreateAsync();
        var drafts = new Drafts();
        using (var first = world.Page(drafts))
        {
            await first.LoadSession(Day, readyRoute: world.Route);
            await first.ReportPainCommand.ExecuteAsync(null);
        }
        if (painted) await world.Copies.KeepActiveAsync(new ActiveWorkoutCopy(world.Route, DateTime.UtcNow.AddMinutes(-20), 600, Detail()));
        var resumed = world.Session.ResumeCalls;

        using var next = world.Page(drafts);
        await next.LoadSession(Day, readyRoute: world.Route);

        Assert.True(next.IsSessionPaused);
        Assert.Equal("Hinge", next.CurrentExercise!.Name);
        Assert.Equal(resumed, world.Session.ResumeCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_resume_the_server_did_not_answer_waits_on_the_paused_page_with_its_own_resume(bool painted)
    {
        var world = await World.CreateAsync();
        if (painted) await world.Copies.KeepActiveAsync(new ActiveWorkoutCopy(world.Route, DateTime.UtcNow.AddMinutes(-20), 600, Detail()));
        world.Session.ResumeFailure = new HttpRequestException("offline");
        using var page = world.Page();

        await page.LoadSession(Day, readyRoute: world.Route);
        Assert.True(page.IsSessionPaused);
        Assert.True(page.IsSessionBodyReady);
        Assert.False(page.IsSessionUnavailable);
        Assert.NotEmpty(page.ErrorText);

        world.Session.ResumeFailure = null;
        await page.ResumeSessionCommand.ExecuteAsync(null);
        Assert.True(page.IsSessionRunning);
        Assert.Empty(page.ErrorText);
    }

    [Fact]
    public async Task Next_set_weight_survives_a_kill_mid_workout()
    {
        var world = await World.CreateAsync();
        var drafts = new Drafts();
        using (var first = world.Page(drafts))
        {
            await first.LoadSession(Day, readyRoute: world.Route);
            first.CurrentExercise!.Sets[0].WeightInput = "22.5";
            await first.TapAsync(world.Clock);
            Assert.Equal("22.5", first.CurrentExercise.Sets[1].WeightInput);
        }
        await world.Copies.KeepActiveAsync(new ActiveWorkoutCopy(world.Route, DateTime.UtcNow.AddMinutes(-20), 600, Detail()));
        // The server answers with other rows than the phone's copy, here without a suggested load.
        world.Session.Detail = Detail() with { Exercises = Detail().Exercises.Select(row =>
            row with { Sets = row.Sets.Select(set => set with { WeightKg = 0 }).ToList() }).ToArray() };

        using var next = world.Page(drafts);
        await next.LoadSession(Day, readyRoute: world.Route);

        Assert.True(next.CurrentExercise!.Sets[0].IsCompleted);
        Assert.Equal("22.5", next.CurrentExercise.Sets[1].WeightInput);
    }

    [Fact]
    public async Task The_workout_in_progress_is_the_only_source_and_opens_running_on_the_next_open_set()
    {
        var world = await World.CreateAsync();
        // An older plan copy of the same day must never win over the workout in progress.
        await world.Copies.KeepActiveAsync(new ActiveWorkoutCopy(world.Route, DateTime.UtcNow.AddMinutes(-20), 600,
            Detail() with { Title = "In progress", Exercises = Detail().Exercises.Select((row, index) =>
                index == 0 ? row with { IsLogged = true } : row).ToArray() }));
        world.Session.Detail = world.Copies.Active!.Detail;
        using var page = world.Page();

        var opening = page.LoadSession(Day, readyRoute: world.Route);
        Assert.True(page.IsExerciseFlow);
        Assert.False(page.IsSessionPaused);
        Assert.Equal("In progress", page.DayTitle);
        Assert.Equal("Hinge", page.CurrentExercise!.Name);
        Assert.Equal("10:00", page.PausedElapsedText);
        await opening;
        Assert.False(page.IsSessionPaused);
        Assert.Equal(1, world.Session.ResumeCalls);
    }

    [Fact]
    public async Task A_swap_on_screen_is_kept_when_the_page_answer_is_older()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;

        await page.OpenSwapPanelCommand.ExecuteAsync(null);
        page.SelectSwapCandidateCommand.Execute(page.SwapCandidates[0]);
        world.Session.Detail = world.Session.Detail with
        {
            Exercises = world.Session.Detail.Exercises.Select((row, index) => index == 0
                ? row with { ExerciseId = 90, Name = "Leg press" } : row).ToArray()
        };
        await page.ConfirmSwapCommand.ExecuteAsync(null);

        Assert.Equal("Leg press", page.CurrentExercise!.Name);
        Assert.Equal("Leg press", world.Copies.Peek(Day)!.Exercises[0].Name);
    }

    [Fact]
    public async Task A_completed_set_of_the_exercise_blocks_the_swap_before_any_candidate_is_offered()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;
        var exercise = page.CurrentExercise!;
        exercise.Sets[0].IsCompleted = true;

        await page.OpenSwapPanelCommand.ExecuteAsync(null);

        Assert.True(page.IsSwapPanelVisible);
        Assert.Equal("Workout_Swap_AfterCompletedSet", page.SwapStatusTextKey);
        Assert.Empty(page.SwapCandidates);
        Assert.Equal(0, world.Session.SwapCalls);
        Assert.Equal(exercise.Name, page.CurrentExercise!.Name);
    }

    [Fact]
    public async Task A_swap_refused_for_a_logged_set_says_so_keeps_the_exercise_and_the_entered_values()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;
        page.CurrentExercise!.Sets[0].WeightInput = "42.5";
        var before = page.CurrentExercise.Name;
        world.Session.SwapFailure = new WorkoutSwapRefusedException(WorkoutSwapRefusedException.AfterLoggedSetCode);

        await page.OpenSwapPanelCommand.ExecuteAsync(null);
        page.SelectSwapCandidateCommand.Execute(page.SwapCandidates[0]);
        await page.ConfirmSwapCommand.ExecuteAsync(null);

        Assert.Equal("Workout_Swap_AfterLoggedSet", page.SwapStatusTextKey);
        Assert.Equal(before, page.CurrentExercise!.Name);
        Assert.Equal("42.5", page.CurrentExercise.Sets[0].WeightInput);
        // The refusal did not commit, so the next confirm sends the swap again instead of accepting the old row.
        world.Session.SwapFailure = null;
        await page.ConfirmSwapCommand.ExecuteAsync(null);
        Assert.Equal(2, world.Session.SwapCalls);
    }

    [Fact]
    public async Task A_swap_refused_for_an_edited_workout_says_so_and_keeps_the_exercise()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;
        var before = page.CurrentExercise!.Name;
        world.Session.SwapFailure = new WorkoutSwapRefusedException(WorkoutSwapRefusedException.AfterOccurrenceEditCode);

        await page.OpenSwapPanelCommand.ExecuteAsync(null);
        page.SelectSwapCandidateCommand.Execute(page.SwapCandidates[0]);
        await page.ConfirmSwapCommand.ExecuteAsync(null);

        Assert.Equal("Workout_Swap_AfterOccurrenceEdit", page.SwapStatusTextKey);
        Assert.Equal(before, page.CurrentExercise!.Name);
    }

    [Fact]
    public async Task A_swap_the_started_workout_did_not_take_is_said_and_keeps_the_entered_values()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;
        page.CurrentExercise!.Sets[0].WeightInput = "42.5";
        var before = page.CurrentExercise.Name;

        await page.OpenSwapPanelCommand.ExecuteAsync(null);
        page.SelectSwapCandidateCommand.Execute(page.SwapCandidates[0]);
        await page.ConfirmSwapCommand.ExecuteAsync(null);

        Assert.True(page.IsSwapPanelVisible);
        Assert.Equal("Workout_Swap_NotApplied", page.SwapStatusTextKey);
        Assert.True(page.CanDismissSwap);
        Assert.Equal(before, page.CurrentExercise!.Name);
        Assert.Equal("42.5", page.CurrentExercise.Sets[0].WeightInput);
    }

    [Fact]
    public async Task Reloading_after_a_refusal_brings_the_entered_values_back_into_the_same_exercise()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        page.CurrentExercise!.Sets[0].WeightInput = "42.5";
        world.Start.SetException(new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PrescriptionChanged));
        await opening;
        world.Session.Existing = false;

        await page.RetryLoadCommand.ExecuteAsync(null);

        Assert.False(page.IsSessionUnavailable);
        Assert.True(page.ShowActivityIntro);
        Assert.Equal("42.5", page.SelectedActivity!.Exercises[0].Sets[0].WeightInput);
    }

    [Fact]
    public async Task Start_navigates_with_the_known_workout_before_the_server_answers_and_ignores_a_second_tap()
    {
        var world = await World.CreateAsync();
        var opened = new List<WorkoutOpening?>();
        var starts = new List<StartWorkoutSessionCommand>();
        var intent = new WorkoutStartIntent(_ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(null),
            command => { starts.Add(command); return world.Start.Task; },
            _ => throw new InvalidOperationException("The old way waits for the answer."), copies: world.Copies,
            openNow: (_, opening) => { opened.Add(opening); return Task.CompletedTask; });
        var state = ReadyWorkoutState.Preparing() with
        {
            CanStart = true, CanResume = false, OccurrenceId = Occurrence, PlanId = Guid.NewGuid(),
            RevisionId = Guid.NewGuid(), PlanVersion = 1,
            Occurrences = [new RollingPlanOccurrenceDto(Occurrence, null, DateOnly.FromDateTime(DateTime.Today), null, null,
                "STRENGTH", false, true, false, false, false, string.Empty, 6, "Start", string.Empty)]
        };
        Assert.Equal(Day, state.BoundDayId);

        var first = intent.OpenReadyAsync(state, Day, _ => Task.FromResult<Guid?>(Owner), () => true);
        var second = intent.OpenReadyAsync(state, Day, _ => Task.FromResult<Guid?>(Owner), () => true);

        var opening = Assert.Single(opened);
        Assert.Equal(Assert.Single(starts).SessionId, opening!.Route.SessionId);
        Assert.False(first.IsCompleted);
        world.Start.SetException(new HttpRequestException("offline"));
        Assert.True(await first);
        Assert.True(await second);
    }

    [Fact]
    public async Task Swap_alternatives_are_there_when_the_sheet_opens()
    {
        var world = await World.CreateAsync();
        using var page = world.Page();
        var opening = world.OpenStarted(page);
        world.Release();
        await opening;

        var open = page.OpenSwapPanelCommand.ExecuteAsync(null);
        Assert.True(open.IsCompletedSuccessfully);
        Assert.False(page.IsSwapLoading);
        Assert.Equal("Leg press", Assert.Single(page.SwapCandidates).Name);
        Assert.False(page.HasSwapStatus);
    }

    private static WorkoutSessionDetailDto Detail() => new(Day, "Lower body", "", "", false,
        [Row(21, 4, "Squat"), Row(22, 5, "Hinge"), Row(23, 6, "Calf raise")], []);

    private static WorkoutExerciseDetailDto Row(int id, int exercise, string name) =>
        new(id, exercise, name, "STRENGTH", false, [new(1, 20, 10, null, false, 90), new(2, 20, 10, null, false, 90)])
        {
            PlannedSets = 2, UsesWeight = true, LoggedSetsText = "2", LoggedRepsText = "10", LoggedWeightText = "20"
        };

    [Fact]
    public async Task A_finished_workout_is_looked_up_ahead_so_its_tap_opens_without_a_request()
    {
        var world = await World.CreateAsync();
        var older = Guid.NewGuid();
        var latest = Guid.NewGuid();
        world.Session.History.Add(new(older, DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddHours(-2)));
        world.Session.History.Add(new(latest, DateTime.UtcNow.AddHours(-1), DateTime.UtcNow));
        List<Guid> opened = [];
        var train = new WorkoutViewModel(new FinishedDay(), new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            sessionActions: world.Session,
            openCompletedWorkoutAsync: id => { opened.Add(id); return Task.CompletedTask; },
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(Owner),
            overviewScreen: new CachedScreen<WorkoutOverviewResponse>(new TestSnapshotCache(), TimeProvider.System,
                "workout-overview", 1, dateBound: true,
                comparer: JsonValueEqualityComparer<WorkoutOverviewResponse>.Instance));
        await train.LoadDataCommand.ExecuteAsync(null);
        for (var attempt = 0; attempt < 400 && world.Session.HistoryReads == 0; attempt++) await Task.Delay(5);

        await train.OpenWorkoutCommand.ExecuteAsync(new WorkoutItem { WorkoutDayId = Day, IsCompleted = true });

        Assert.Equal([latest], opened);
        Assert.Equal(1, world.Session.HistoryReads);
    }

    private sealed class FinishedDay : IWorkoutOverviewUseCase
    {
        public Task<WorkoutOverviewResponse> LoadAsync(WorkoutOverviewRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkoutOverviewResponse("Plan", "", [
                new WorkoutListEntry(Day, "STRENGTH", "Today", "Full body", "18 min", "4 exercises", false, true, 4, 1) { DayOrder = 1 }
            ], [
                new WorkoutScheduleEntry(DateOnly.FromDateTime(DateTime.Today), 0, "Today", "STRENGTH", "Full body", Day, true, false, true)
            ], []));
        public Task RescheduleAsync(RescheduleWorkoutDayRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetSessionOptionalAsync(SetWorkoutSessionOptionalRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class World
    {
        public required ReadySessionRoute Route { get; init; }
        public required SessionFake Session { get; init; }
        public required WorkoutSessionCopies Copies { get; init; }
        public TaskCompletionSource<ActiveWorkoutSessionSnapshot> Start { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int StartRequests { get; private set; }

        public static async Task<World> CreateAsync()
        {
            var route = new ReadySessionRoute(Day, Guid.NewGuid(), Occurrence);
            var session = new SessionFake { Detail = WorkoutSessionOpeningTests.Detail(), Route = route };
            var copies = new WorkoutSessionCopies((_, _) => Task.FromResult(WorkoutSessionOpeningTests.Detail()),
                new CachedScreen<WorkoutDetailCopies>(new TestSnapshotCache(), TimeProvider.System, "workout-details", 1,
                    dateBound: true, comparer: JsonValueEqualityComparer<WorkoutDetailCopies>.Instance),
                _ => Task.FromResult<Guid?>(Owner), TimeProvider.System);
            await copies.WarmAsync([Day]);
            return new World { Route = route, Session = session, Copies = copies };
        }

        public WorkoutSessionViewModel Page(ITokenStorage? drafts = null, Func<Task>? planAdjusted = null) => new(Session,
            new NoCycle(), _ => Task.CompletedTask, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(Owner),
            copies: Copies, protectedRecovery: drafts, clock: Clock, planAdjustedAsync: planAdjusted);

        /// <summary>Time between two taps; a double tap is one that leaves it alone.</summary>
        public SetClock Clock { get; } = new();

        public Task OpenStarted(WorkoutSessionViewModel page) => page.LoadSession(Day, readyRoute: Route,
            opening: new WorkoutOpening(Route, () => { StartRequests++; return Start.Task; }));

        /// <summary>Lets the start answer arrive; after a failure it answers the repeated request.</summary>
        public void Release()
        {
            if (Start.Task.IsCompleted) Start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Start.SetResult(Session.Active());
        }
    }

    private sealed class Drafts : ITokenStorage
    {
        private readonly Dictionary<string, string> _values = [];
        public Task<string?> GetAsync(string key) => Task.FromResult(_values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value) { _values[key] = value; return Task.CompletedTask; }
        public void Remove(string key) => _values.Remove(key);
        public void RemoveAll() => _values.Clear();
        public void Rewrite(Func<string, string> change)
        {
            var before = string.Concat(_values.Values);
            foreach (var key in _values.Keys.ToArray()) _values[key] = change(_values[key]);
            Assert.NotEqual(before, string.Concat(_values.Values));
        }
    }

    private sealed class NoCycle : ICycleOverviewUseCase
    {
        public Task<CycleOverviewSnapshot?> LoadAsync(DateTime start, DateTime end, CancellationToken ct = default) =>
            Task.FromResult<CycleOverviewSnapshot?>(null);
    }

    private sealed class SessionFake : IWorkoutSessionActionUseCase
    {
        public required WorkoutSessionDetailDto Detail { get; set; }
        public required ReadySessionRoute Route { get; init; }
        public List<LogWorkoutSessionRequest> Saves { get; } = [];
        public int ResumeCalls { get; private set; }
        public bool Existing { get; set; } = true;

        public ActiveWorkoutSessionSnapshot Active() => new(Route.SessionId, "Session", DateTime.UtcNow, null, 0, 0, null,
            null, false, false, [], PlannedWorkoutDayId: Day) { OccurrenceId = Occurrence, ConfirmedActiveSeconds = 600 };

        public Task<WorkoutSessionDetailDto> GetDetailAsync(int dayId, CancellationToken ct = default) => Task.FromResult(Detail);
        public Task<ActiveWorkoutSessionSnapshot?> GetPlannedSessionAsync(int dayId, CancellationToken ct = default) =>
            Task.FromResult<ActiveWorkoutSessionSnapshot?>(Existing ? Active() : null);
        public Task<ActiveWorkoutSessionSnapshot> ResumePlannedTimingAsync(Guid id, Guid operationId, CancellationToken ct = default)
        {
            ResumeCalls++;
            return ResumeFailure is { } failure ? Task.FromException<ActiveWorkoutSessionSnapshot>(failure) : Task.FromResult(Active() with { TimingIntervalId = Guid.NewGuid() });
        }
        public Task<ActiveWorkoutSessionSnapshot> CheckpointPlannedTimingAsync(Guid id, Guid operationId, Guid intervalId,
            int measured, bool pause, CancellationToken ct = default) =>
            // The server counts an interval from its beginning: a later checkpoint replaces the earlier one.
            TimingFailure is { } failure ? Task.FromException<ActiveWorkoutSessionSnapshot>(failure)
                : HeldPause is { } held && pause ? held.Task
                : Task.FromResult(Active() with { TimingIntervalId = intervalId, ConfirmedActiveSeconds = 600 + measured });
        public TaskCompletionSource<ActiveWorkoutSessionSnapshot>? HeldPause { get; set; }
        public Exception? TimingFailure { get; set; }
        public Exception? ResumeFailure { get; set; }
        public TaskCompletionSource? HeldSave { get; set; }
        public Task LogAsync(LogWorkoutSessionRequest request, CancellationToken ct = default)
        {
            Saves.Add(request);
            return HeldSave?.Task ?? Task.CompletedTask;
        }
        public Task<IReadOnlyList<WorkoutSwapCandidateDto>> GetSwapCandidatesAsync(int id, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkoutSwapCandidateDto>>([new(90, "Leg press", "Same muscles", "Machine", "Quads")]);
        public Exception? SwapFailure { get; set; }
        public int SwapCalls { get; private set; }
        public Task SwapAsync(SwapWorkoutExerciseRequest request, CancellationToken ct = default)
        {
            SwapCalls++;
            return SwapFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        }
        public Task<ActiveWorkoutSessionSnapshot> StartPlannedSessionAsync(int dayId, Guid id, DateTime started, CancellationToken ct = default) => Task.FromResult(Active());
        public Task<ActiveWorkoutSessionSnapshot> FinishPlannedSessionAsync(Guid id, DateTime completed, int duration, int? rpe = null, decimal? distance = null, CancellationToken ct = default) => throw new NotSupportedException();
        public List<PlannedWorkoutSessionHistoryEntry> History { get; } = [];
        public int HistoryReads { get; private set; }
        public Task<IReadOnlyList<PlannedWorkoutSessionHistoryEntry>> GetPlannedSessionHistoryAsync(int dayId, CancellationToken ct = default)
        {
            HistoryReads++;
            return Task.FromResult<IReadOnlyList<PlannedWorkoutSessionHistoryEntry>>(History);
        }
        public Task AbandonPlannedSessionAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkoutMovementNoteDto> GetMovementNoteAsync(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveMovementNoteAsync(SaveWorkoutMovementNoteRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetExerciseOptionalAsync(SetWorkoutExerciseOptionalRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SplitSupersetAsync(SplitWorkoutSupersetRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
