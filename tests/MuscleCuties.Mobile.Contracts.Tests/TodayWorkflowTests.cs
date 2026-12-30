using System.Globalization;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Overview;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using MuscleCuties.UseCases.Features.Caching;
using Xunit;
using ActiveWorkoutSessionSnapshot = MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>P3 Today workflow contracts: the decision shared with Train and the live Today rings.</summary>
public sealed class TodayWorkflowTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    [Theory]
    [InlineData("Verified", ReadyWorkoutKind.Verified, "Dashboard_Workout_StartWorkout")]
    [InlineData("Missed", ReadyWorkoutKind.Missed, "Dashboard_Workout_StartWorkout")]
    [InlineData("Returning", ReadyWorkoutKind.Returning, "Workout_Overview_ResumeWorkout")]
    [InlineData("Completed", ReadyWorkoutKind.Completed, "Workout_Featured_ViewHistory")]
    [InlineData("Rest", ReadyWorkoutKind.Rest, "")]
    [InlineData("Failed", ReadyWorkoutKind.ServiceFailure, "Dashboard_Shared_Retry")]
    [InlineData("Safety", ReadyWorkoutKind.SafetyBlocked, "Workout_Ready_ReviewSafetyAction")]
    [InlineData("NoFit", ReadyWorkoutKind.NoFit, "Workout_StyleOffer_Review")]
    public async Task TodayAndTrainExposeSameDecisionIdAndCtaForEachFixture(
        string fixture, ReadyWorkoutKind expectedKind, string expectedCta)
    {
        var occurrence = Guid.NewGuid();
        var session = Guid.NewGuid();
        var response = Fixture(fixture, occurrence, session);
        var account = Guid.NewGuid();

        using var today = await LoadTodayAsync(response, account);
        using var train = await LoadTrainAsync(response, account);

        Assert.Equal(expectedKind, today.ReadyWorkout.Kind);
        Assert.Equal(expectedKind, train.ReadyWorkout.Kind);
        Assert.Equal(today.ReadyWorkout.OccurrenceId, train.ReadyWorkout.OccurrenceId);
        Assert.Equal(today.ReadyWorkout.ActiveSessionId, train.ReadyWorkout.ActiveSessionId);
        Assert.Equal(today.ReadyWorkout.PrimaryAction, train.ReadyWorkout.PrimaryAction);
        Assert.Equal(expectedCta, today.ReadyPrimaryActionText);
        Assert.Equal(expectedCta, train.ReadyPrimaryActionText);
        Assert.Equal(today.ReadyStatusText, train.ReadyStatusText);
        Assert.Equal(today.ReadySessionTitle, train.ReadySessionTitle);
        Assert.Equal(today.ReadyWorkingSetsText, train.ReadyWorkingSetsText);
    }

    [Fact]
    public async Task TodayRingsShowUnknownInsteadOfZeroWhenTargetsAreMissing()
    {
        var summary = AdaptivePhaseContextTests.DashboardSummary("Unknown") with
        {
            WorkoutTitle = string.Empty,
            CurrentCycleDay = 0,
            TargetProtein = 0,
            ConsumedProtein = 0,
            TargetCalories = 0,
            ConsumedCalories = 0
        };
        using var today = await LoadTodayAsync(
            PlanResponse("Unsolved", "ReviewConstraints", Guid.NewGuid(), null, noFit: true),
            Guid.NewGuid(), summary);

        Assert.Equal(today.TodayUnknownValue, today.TodayTrainingRingValueText);
        Assert.Equal(today.TodayUnknownValue, today.TodayProteinRingValueText);
        Assert.Equal(today.TodayUnknownValue, today.TodayCycleRingValueText);
        Assert.Equal(today.TodayUnknownValue, today.TodayCaloriesValueText);
        Assert.Equal(0f, today.TodayTrainingRingProgress);
        Assert.Equal(0f, today.TodayProteinRingProgress);
        Assert.Equal(0f, today.TodayCycleRingProgress);
        Assert.Equal(0f, today.TodayCaloriesRingProgress);
    }

    [Fact]
    public async Task AWorkoutInProgressShowsHowFarItIsAndIsNotCountedAsDone()
    {
        var account = Guid.NewGuid();
        var occurrence = Guid.NewGuid();
        var active = new RollingPlanSession(Guid.NewGuid(), occurrence, Guid.NewGuid());
        var day = WorkoutSessionActionRule.ToLegacyIdentifier(occurrence);
        WorkoutExerciseDetailDto Row(int id, bool logged) => new(id, id, "Row", "STRENGTH", logged, []);
        var detail = new WorkoutSessionDetailDto(day, "Full body", "", "", false,
            [.. Enumerable.Range(1, 6).Select(id => Row(id, id == 1))], []) { EstimatedTotalMinutes = 27.4m };
        var copies = new WorkoutSessionCopies((_, _) => Task.FromResult(detail),
            new CachedScreen<WorkoutDetailCopies>(new TestSnapshotCache(), TimeProvider.System, "workout-details", 1,
                dateBound: true, comparer: JsonValueEqualityComparer<WorkoutDetailCopies>.Instance),
            _ => Task.FromResult<Guid?>(account), TimeProvider.System);
        var response = PlanResponse("Ready", "ResumeSession", Guid.NewGuid(), occurrence, active, started: true) with
        {
            PendingWriteId = active.ActiveTimerIntervalId
        };
        var summary = AdaptivePhaseContextTests.DashboardSummary("Luteal") with { WorkoutDurationText = "1 min" };
        using var today = await LoadTodayAsync(response, account, summary, copies: copies);
        Assert.True(today.ReadyWorkout.CanResume);
        Assert.Equal("0/1", today.TodayTrainingRingValueText);
        // Nothing is known about the session yet: no invented minutes or counts.
        Assert.Equal(today.TodayUnknownValue, today.TodayDurationText);
        Assert.Equal(today.TodayUnknownValue, today.TodayExercisesText);

        var raised = new List<string?>();
        today.PropertyChanged += (_, change) => raised.Add(change.PropertyName);
        await copies.KeepActiveAsync(new ActiveWorkoutCopy(
            new ReadySessionRoute(day, active.SessionId, occurrence), DateTime.UtcNow, 60, detail));
        Assert.Equal("Dashboard_Today_ExercisesOfFormat:1,6", today.TodayExercisesText);
        Assert.Equal(DisplayFormat.Minutes(28), today.TodayDurationText);
        Assert.Contains(nameof(DashboardViewModel.TodayExercisesText), raised);
        Assert.Equal("Workout_Overview_ResumeWorkout", today.ReadyPrimaryActionText);

        // With every exercise done, the button names the step that is left.
        await copies.KeepActiveAsync(copies.Active! with
        {
            Detail = detail with { Exercises = [.. detail.Exercises.Select(row => row with { IsLogged = true })] }
        });
        Assert.Equal("Workout_Overview_ReviewSave", today.ReadyPrimaryActionText);
    }

    [Fact]
    public async Task TodayRingsUseRealTargetsAndWeekStripMarksPlannedDays()
    {
        var monday = Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
        var occurrences = new[]
        {
            new RollingPlanOccurrenceDto(Guid.NewGuid(), null, monday, null, null, "Strength", false, true,
                false, true, false, "Started", 3, "Keep", RollingPlanReason.PlanCurrent),
            new RollingPlanOccurrenceDto(Guid.NewGuid(), null, monday.AddDays(2), null, null, "Strength", false,
                true, false, false, false, "Scheduled", 3, "Keep", RollingPlanReason.PlanCurrent),
            new RollingPlanOccurrenceDto(Guid.NewGuid(), null, monday.AddDays(4), null, null, "Strength", false,
                true, false, false, false, "Scheduled", 3, "Keep", RollingPlanReason.PlanCurrent)
        };
        var response = PlanResponse("Ready", "StartSession", Guid.NewGuid(), occurrences[0].OccurrenceId) with
        {
            Occurrences = occurrences
        };
        var summary = AdaptivePhaseContextTests.DashboardSummary("Luteal") with
        {
            WorkoutTitle = string.Empty,
            CurrentCycleDay = 3,
            PredictedCycleLength = 28,
            ConsumedProtein = 82,
            TargetProtein = 120,
            ConsumedCalories = 1240,
            TargetCalories = 2210
        };
        using var today = await LoadTodayAsync(response, Guid.NewGuid(), summary);

        Assert.Equal("1/3", today.TodayTrainingRingValueText);
        Assert.InRange(today.TodayTrainingRingProgress, 0.33f, 0.34f);
        Assert.NotEqual(today.TodayUnknownValue, today.TodayProteinRingValueText);
        Assert.InRange(today.TodayProteinRingProgress, 0.68f, 0.69f);
        Assert.Equal("3", today.TodayCycleRingValueText);
        Assert.InRange(today.TodayCycleRingProgress, 0.10f, 0.11f);
        Assert.Equal(DisplayFormat.WholeNumber(1240), today.TodayCaloriesValueText);
        Assert.Equal(UiTextCatalog.Format("Dashboard_Today_CaloriesOfFormat", DisplayFormat.WholeNumber(2210)),
            today.TodayCaloriesOfText);

        var days = today.TodayWeekDays;
        Assert.Equal(7, days.Count);
        var selected = Assert.Single(days, day => day.IsSelected);
        Assert.Equal(DateTime.Today.Day.ToString(CultureInfo.InvariantCulture), selected.DayNumber);
        Assert.Equal(3, days.Count(day => day.IsOccupied));
        Assert.Contains(DisplayFormat.DayMonthLongWithWeekday(DateTime.Today), selected.AccessibilityText);
        Assert.Contains(UiTextCatalog.Get("Dashboard_Today_WeekDayTodayA11y"), selected.AccessibilityText);
        Assert.Equal(3, days.Count(day => day.AccessibilityText.Contains(UiTextCatalog.Get("Dashboard_Today_WeekDayPlannedA11y"), StringComparison.Ordinal) ||
            day.AccessibilityText.Contains(UiTextCatalog.Get("Dashboard_Today_WeekDayDoneA11y"), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task TodayShowsWorkoutOnHoldOnlyForASavedPause()
    {
        var occurrence = Guid.NewGuid();
        var session = Guid.NewGuid();
        var account = Guid.NewGuid();
        var paused = PlanResponse("Ready", "StartSession", Guid.NewGuid(), null,
            active: new RollingPlanSession(session, occurrence, null, null, 2, true));
        using (var today = await LoadTodayAsync(paused, account))
        {
            Assert.Equal(ReadyWorkoutKind.Returning, today.ReadyWorkout.Kind);
            Assert.True(today.IsWorkoutOnHold);
            Assert.False(today.ShowTodayPrimaryScreen);
            Assert.True(today.ShowTodayGreetingHeader);
        }

        var running = PlanResponse("Ready", "StartSession", Guid.NewGuid(), null,
            active: new RollingPlanSession(session, occurrence, null, null, 2, false));
        using (var today = await LoadTodayAsync(running, account))
        {
            Assert.False(today.IsWorkoutOnHold);
            Assert.True(today.ShowTodayPrimaryScreen);
            Assert.True(today.ShowTodayGreetingHeader);
        }
    }

    [Fact]
    public async Task RestrictedTodayShowsTheSafetySentenceAsBodyAndOffersNoStartOrResume()
    {
        var occurrence = Guid.NewGuid();
        var response = PlanResponse("Ready", "StartSession", Guid.NewGuid(), occurrence, safety: true,
            active: new RollingPlanSession(Guid.NewGuid(), occurrence, null, null, 2, true));
        using var today = await LoadTodayAsync(response, Guid.NewGuid());

        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, today.ReadyWorkout.Kind);
        Assert.False(today.ShowTodaySessionEyebrow);
        Assert.True(today.ShowTodayStatusBody);
        Assert.Equal(today.ReadyStatusText, today.TodayStatusBodyText);
        Assert.False(today.IsWorkoutOnHold);
        Assert.False(today.ShowTodayPreviewLink);
        Assert.False(today.ShowTodayPlayGlyph);
        Assert.Equal("Workout_Ready_ReviewSafetyAction", today.ReadyPrimaryActionText);
    }

    [Fact]
    public async Task VerifiedTodayKeepsTheEyebrowAndMarksStartWithThePlayGlyph()
    {
        using var today = await LoadTodayAsync(
            PlanResponse("Ready", "StartSession", Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid());

        Assert.True(today.ShowTodaySessionEyebrow);
        Assert.False(today.ShowTodayStatusBody);
        Assert.True(today.ShowTodayPlayGlyph);
    }

    [Fact]
    public async Task ASymptomNoticeSitsBesideTheEyebrowAndKeepsStart()
    {
        using var today = await LoadTodayAsync(
            PlanResponse("Ready", "StartSession", Guid.NewGuid(), Guid.NewGuid()) with { SymptomNotice = true }, Guid.NewGuid());

        Assert.True(today.ShowTodayStatusBody);
        Assert.True(today.ShowTodaySessionEyebrow);
        Assert.True(today.ShowTodayPlayGlyph);
    }

    [Fact]
    public async Task HiddenCycleTileSaysHiddenWithoutDayOrEstimate()
    {
        var context = AdaptivePhaseContextTests.CreateContext(out _);
        using var today = AdaptivePhaseContextTests.CreateDashboard(context,
            new StubDashboard(AdaptivePhaseContextTests.DashboardSummary("Luteal", cycleDay: 17)));
        await today.LoadDataCommand.ExecuteAsync(null);
        await context.RefreshAsync();
        Assert.True(await context.SetHiddenAsync(true));

        Assert.Equal("Dashboard_Today_CycleHidden", today.TodayCycleRingValueText);
        Assert.Equal("Dashboard_Today_CycleHiddenA11y", today.TodayCycleRingAccessibilityText);
        Assert.Equal(0f, today.TodayCycleRingProgress);
    }

    [Fact]
    public async Task NothingTodayWithALaterSessionIsARestDayOnTodayAndTrain()
    {
        var response = FutureOnly();
        var account = Guid.NewGuid();
        var summary = AdaptivePhaseContextTests.DashboardSummary("Luteal") with { WorkoutDayId = 0 };

        using var today = await LoadTodayAsync(response, account, summary);
        using var train = await LoadTrainAsync(response, account);

        Assert.Equal(ReadyWorkoutKind.Rest, today.ReadyWorkout.Kind);
        Assert.Equal(ReadyWorkoutKind.Rest, train.ReadyWorkout.Kind);
        Assert.True(today.ShowTodayRestScreen);
        Assert.False(today.IsPlanUnavailable);
        Assert.True(today.HasTodayRestNextSession);
        Assert.False(train.ReadyWorkout.CanStart || train.ReadyHasAction || train.ShowTrainFooter);
        Assert.Equal("Dashboard_Workout_RestDay", train.TrainSafeTitle);
        Assert.StartsWith("Workout_Bloom_RestNextFormat:", train.TrainSafeBody, StringComparison.Ordinal);
        Assert.True(train.HasTrainSafeBody);
    }

    [Fact]
    public async Task ASessionFinishedEarlyReadsAsDoneAndTheNextOneIsTheNextUnfinished()
    {
        var early = Guid.NewGuid();
        var next = Guid.NewGuid();
        RollingPlanOccurrenceDto Session(Guid id, int days, bool started) => new(id, null, Today.AddDays(days), null, null,
            "Strength", false, false, false, started, false, started ? "Started" : "Scheduled", 3, "Keep",
            RollingPlanReason.PlanCurrent);
        var response = FutureOnly() with { Occurrences = [Session(early, 1, true), Session(next, 3, false)] };
        var summary = AdaptivePhaseContextTests.DashboardSummary("Luteal") with
        {
            WorkoutTitle = "Full body A", WorkoutSubtitle = "Completed Today", WorkoutDurationText = "34 min",
            WorkoutExercisesCount = "12 sets completed", SessionProgressText = "Completed (900 kg volume)",
            WorkoutActivityTag = "Strength"
        };
        var week = new WorkoutOverviewResponse(null, "Luteal",
            [new WorkoutListEntry(WorkoutSessionActionRule.ToLegacyIdentifier(next), "Strength", "", "Full body B", "45 min", "",
                false, false, 6, 1)], [], []);

        using var today = await LoadTodayAsync(response, Guid.NewGuid(), summary, week: week);
        await today.RefreshWeekSessionsAsync();

        Assert.True(today.IsDoneForToday);
        Assert.True(today.ShowTodayRestScreen);
        Assert.False(today.ShowTodayPrimaryScreen || today.ShowTodayRestIdeas);
        Assert.True(today.ShowTodayDailyCards);
        Assert.Equal("Dashboard_Today_DoneTitle", today.TodayRestTitle);
        // No-break spaces: a line never ends between a number and the word it counts.
        Assert.Equal("Full body A · 34\u00A0min\n12\u00A0sets completed", today.TodayRestBodyText);
        var day = Today.AddDays(3).ToDateTime(TimeOnly.MinValue).ToString("dddd", CultureInfo.CurrentCulture);
        Assert.Contains(day, today.TodayRestNextSessionTitle, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Full body B · 45 min", today.TodayNextSessionDetail);
    }

    [Fact]
    public async Task ASymptomLoggedAfterTheWorkoutKeepsTheDayDoneAndTheWeekCounted()
    {
        var monday = Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
        var summary = AdaptivePhaseContextTests.DashboardSummary("Luteal") with
        {
            WorkoutTitle = "Full body A", WorkoutSubtitle = "Completed Today", WorkoutDurationText = "34 min",
            WorkoutExercisesCount = "12 sets completed", SessionProgressText = "Completed (900 kg volume)",
            WorkoutActivityTag = "Strength"
        };
        WorkoutScheduleEntry Day(int id, DateOnly date, bool done) =>
            new(date, 0, "", "Strength", "Full body", id, date == Today, done, false);
        var week = new WorkoutOverviewResponse(null, "Luteal",
            [new WorkoutListEntry(3, "Strength", "", "Full body B", "45 min", "", false, false, 6, 1)],
            [Day(1, monday, true), Day(2, monday.AddDays(6), false), Day(3, monday.AddDays(9), false)], []);
        var held = PlanResponse("Blocked", "ReviewSafety", Guid.NewGuid(), null) with
        {
            RequiresSafetyReview = true, Occurrences = []
        };

        using var today = await LoadTodayAsync(held, Guid.NewGuid(), summary, week: week);
        await today.RefreshWeekSessionsAsync();

        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, today.ReadyWorkout.Kind);
        Assert.True(today.IsDoneForToday && today.ShowTodayRestScreen);
        Assert.False(today.ShowTodayPrimaryScreen);
        Assert.Equal("Dashboard_Today_DoneTitle", today.TodayRestTitle);
        Assert.Equal("1/2", today.TodayTrainingRingValueText);
        // The week stays counted, and the ring still says that the plan is on hold, as Train does.
        Assert.Equal("Dashboard_Today_PlanOnHold", today.TodayTrainingRingCaption);
        Assert.EndsWith("Dashboard_Today_PlanOnHold", today.TodayTrainingRingAccessibilityText);
        Assert.True(today.HasTodayRestNextSession);
    }

    /// <summary>The plan drops a finished session from its list; the ring must not call that "no plan".</summary>
    [Theory]
    [InlineData(0, "1/1", "Dashboard_Today_ThisWeek")]
    [InlineData(8, "1/1", "Dashboard_Today_ThisWeek")]
    [InlineData(null, "\u00A0", "Dashboard_Today_NoSessionsThisWeek")]
    public async Task APlanWithNothingLeftThisWeekIsNotCalledMissing(int? finishedPlannedInDays, string value, string caption)
    {
        var next = Today.AddDays(9);
        var week = new WorkoutOverviewResponse(null, "Luteal", [],
        [
            .. finishedPlannedInDays is { } days
                ? new[] { new WorkoutScheduleEntry(Today.AddDays(days), 0, "", "Strength", "Full body", 1, days == 0, true, false) }
                : [],
            new WorkoutScheduleEntry(next, 0, "", "Strength", "Full body", 2, false, false, false)
        ], []);
        var rest = PlanResponse("Rest", "Rest", Guid.NewGuid(), null) with { Occurrences = [] };

        using var today = await LoadTodayAsync(rest, Guid.NewGuid(),
            AdaptivePhaseContextTests.DashboardSummary("Luteal"), week: week);
        await today.RefreshWeekSessionsAsync();

        Assert.Equal(value, today.TodayTrainingRingValueText);
        Assert.Equal(caption, today.TodayTrainingRingCaption);
    }

    [Fact]
    public async Task AHoldOnAnOpenDayOffersAQuietActionAndNoDash()
    {
        var held = PlanResponse("Blocked", "ReviewSafety", Guid.NewGuid(), null) with
        {
            RequiresSafetyReview = true, Occurrences = []
        };
        using var today = await LoadTodayAsync(held, Guid.NewGuid(), AdaptivePhaseContextTests.DashboardSummary("Luteal"));

        Assert.True(today.ShowTodayPrimaryScreen);
        Assert.True(today.ShowTodayHoldAction);
        Assert.False(today.ShowTodayPrimaryAction);
        Assert.Equal("Dashboard_Today_PlanOnHold", today.TodayTrainingRingCaption);
        Assert.True(string.IsNullOrWhiteSpace(today.TodayTrainingRingValueText));
    }

    [Fact]
    public async Task ARestDayKeepsTheCheckInAndInsights()
    {
        using var today = await LoadTodayAsync(FutureOnly(), Guid.NewGuid(),
            AdaptivePhaseContextTests.DashboardSummary("Luteal") with { WorkoutDayId = 0 });

        Assert.True(today.ShowTodayRestScreen);
        Assert.True(today.ShowTodayDailyCards);
        Assert.False(today.IsDoneForToday);
        Assert.True(today.ShowTodayRestIdeas);
        Assert.Equal("Dashboard_Workout_RestDay", today.TodayRestTitle);
        // The next session is named once, by its own row.
        Assert.Equal("Dashboard_Today_RestBody", today.TodayRestBodyText);
        Assert.True(today.HasTodayRestNextSession);
    }

    [Fact]
    public async Task RestDayStillMovesTheNextSession()
    {
        var response = FutureOnly();
        var next = response.Occurrences![0];
        var moves = new List<ResolveWorkoutPlanRequest>();
        using var train = await LoadTrainAsync(response, Guid.NewGuid(), request =>
        {
            moves.Add(request);
            return response;
        });

        Assert.True(train.CanMoveReadyWorkout);
        train.StartReadyMoveCommand.Execute(null);
        Assert.True(train.IsRescheduleModalVisible);
        Assert.Equal("Workout_Page_PlaceholderTitle", train.ReschedulingWorkoutTitle);
        var week = train.AvailableRescheduleDates;
        Assert.Equal(Enumerable.Range(0, 7), week.Select(option => option.Column));
        Assert.Equal(next.LocalDate, Assert.Single(week, option => option.IsCurrent).Date);
        Assert.All(week, option => Assert.Contains(option.StatusText, option.AccessibilityText));
        Assert.Equal(week.Single(option => option.IsCurrent).SummaryText, train.RescheduleCurrentDayText);
        Assert.Equal(week[0], train.SelectedRescheduleDate);
        await train.ConfirmRescheduleCommand.ExecuteAsync(null);

        var move = Assert.Single(moves);
        Assert.Equal(next.OccurrenceId, move.OneOffMoveOccurrenceId);
        Assert.Equal(Today, move.MoveTargetDate);
        Assert.True(train.HasPlanChangeMessage);
        train.ClearPlanChangeNote();
        Assert.False(train.HasPlanChangeMessage);
    }

    [Fact]
    public async Task TheNoteAboutAMoveGoesOnceAWorkoutIsFinished()
    {
        var response = FutureOnly();
        using var train = await LoadTrainAsync(response, Guid.NewGuid(), _ => response);
        train.StartReadyMoveCommand.Execute(null);
        await train.ConfirmRescheduleCommand.ExecuteAsync(null);
        Assert.True(train.HasPlanChangeMessage);

        train.MarkSessionCompleted(1);

        Assert.False(train.HasPlanChangeMessage);
    }

    [Fact]
    public async Task TheMoveRowIsGoneWhenNothingIsLeftToMove()
    {
        using var movable = await LoadTrainAsync(FutureOnly(), Guid.NewGuid(), _ => FutureOnly());
        Assert.NotEmpty(movable.MoveRowDetail);
        using var empty = await LoadTrainAsync(FutureOnly() with { Occurrences = [] }, Guid.NewGuid(), _ => FutureOnly());
        Assert.False(empty.CanMoveReadyWorkout);
        Assert.Empty(empty.MoveRowDetail);
        Assert.False(empty.ShowsMoveRow);
    }

    [Theory]
    [InlineData("Offline", ReadyWorkoutKind.Verified)]
    [InlineData("Unavailable", ReadyWorkoutKind.ServiceFailure)]
    [InlineData("Unsolved", ReadyWorkoutKind.NoFit)]
    [InlineData("Date", ReadyWorkoutKind.ServiceFailure)]
    [InlineData("Zone", ReadyWorkoutKind.ServiceFailure)]
    [InlineData("Pending", ReadyWorkoutKind.PendingSync)]
    [InlineData("Active", ReadyWorkoutKind.Returning)]
    public void AFailureOrUnfinishedWorkNeverReadsAsARestDay(string fixture, ReadyWorkoutKind expected)
    {
        var response = FutureOnly();
        response = fixture switch
        {
            "Unavailable" => response with { Outcome = RollingPlanResolutionOutcome.ServiceUnavailable },
            "Unsolved" => response with
            {
                Outcome = RollingPlanResolutionOutcome.Unsolved,
                ReasonCodes = [RollingPlanReason.NoEligibleContent]
            },
            "Date" => response with { LocalDate = Today.AddDays(-1) },
            "Zone" => response with { TimeZoneId = "Etc/Other" },
            "Pending" => response with { PendingWriteId = Guid.NewGuid() },
            "Active" => response with
            {
                ActiveSession = new RollingPlanSession(Guid.NewGuid(), Guid.NewGuid(), null, null, 2, false)
            },
            _ => response
        };

        var state = ReadyWorkoutState.FromResolution(response, Context() with { NetworkAvailable = fixture != "Offline" },
            true, Today, TimeZoneInfo.Local.Id);

        Assert.Equal(expected, state.Kind);
        Assert.Equal(fixture == "Active", state.CanResume);
    }

    [Fact]
    public async Task PreviewExercisesOpensTheBoundSessionIntroWithoutStarting()
    {
        var occurrence = Guid.NewGuid();
        var opened = new List<string>();
        var starts = new List<StartWorkoutSessionCommand>();
        using var today = await LoadTodayAsync(Fixture("Verified", occurrence, Guid.NewGuid()), Guid.NewGuid(),
            opened: opened, startIntent: RecordingIntent(starts));

        await today.PreviewWorkoutCommand.ExecuteAsync(null);

        Assert.Equal($"session:{WorkoutSessionActionRule.ToLegacyIdentifier(occurrence)}", Assert.Single(opened));
        Assert.Empty(starts);
    }

    [Fact]
    public async Task PreviewExercisesFallsBackToTrainWithoutABoundSession()
    {
        var opened = new List<string>();
        using var today = await LoadTodayAsync(Fixture("NoFit", Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid(),
            opened: opened);

        await today.PreviewWorkoutCommand.ExecuteAsync(null);

        Assert.Equal("train", Assert.Single(opened));
    }

    [Fact]
    public async Task TrainRowOfTheReadySessionPreviewsAndOnlyStartCreatesIt()
    {
        var occurrence = Guid.NewGuid();
        var day = WorkoutSessionActionRule.ToLegacyIdentifier(occurrence);
        var opened = new List<int>();
        var starts = new List<StartWorkoutSessionCommand>();
        using var train = await LoadTrainAsync(Fixture("Verified", occurrence, Guid.NewGuid()), Guid.NewGuid(),
            opened: opened, startIntent: RecordingIntent(starts));

        await train.OpenWorkoutCommand.ExecuteAsync(new WorkoutItem { WorkoutDayId = day });

        Assert.Equal(day, Assert.Single(opened));
        Assert.Empty(starts);

        await train.ReadyPrimaryCommand.ExecuteAsync(null);

        Assert.Equal(occurrence, Assert.Single(starts).ReadyBinding!.OccurrenceId);
    }

    [Fact]
    public async Task TrainRowOnARestDayPreviewsAndStaysARestDay()
    {
        var response = FutureOnly();
        var day = WorkoutSessionActionRule.ToLegacyIdentifier(response.Occurrences![0].OccurrenceId!.Value);
        var opened = new List<int>();
        var starts = new List<StartWorkoutSessionCommand>();
        using var train = await LoadTrainAsync(response, Guid.NewGuid(), opened: opened,
            startIntent: RecordingIntent(starts));

        await train.OpenWorkoutCommand.ExecuteAsync(new WorkoutItem { WorkoutDayId = day });

        Assert.Equal(day, Assert.Single(opened));
        Assert.Empty(starts);
        Assert.Equal(ReadyWorkoutKind.Rest, train.ReadyWorkout.Kind);
    }

    private static WorkoutStartIntent RecordingIntent(List<StartWorkoutSessionCommand> starts) =>
        new(_ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(null), command =>
        {
            starts.Add(command);
            return Task.FromResult(new ActiveWorkoutSessionSnapshot(command.SessionId, "Session", DateTime.UtcNow, null,
                0, 0, null, null, false, false, [], PlannedWorkoutDayId: command.PlannedWorkoutDayId)
            { OccurrenceId = command.ReadyBinding!.OccurrenceId });
        }, _ => Task.CompletedTask);

    private static RollingPlanResolutionResponse FutureOnly()
    {
        var response = PlanResponse("Ready", "StartSession", Guid.NewGuid(), Guid.NewGuid());
        var first = response.Occurrences!.Single() with { LocalDate = Today.AddDays(1) };
        return response with
        {
            Occurrences = [first, first with { OccurrenceId = Guid.NewGuid(), LocalDate = Today.AddDays(3) }]
        };
    }

    private static RollingPlanResolutionResponse Fixture(string name, Guid occurrence, Guid session)
    {
        var plan = Guid.NewGuid();
        return name switch
        {
            "Verified" => PlanResponse("Ready", "StartSession", plan, occurrence),
            "Missed" => PlanResponse("Ready", "StartSession", plan, occurrence, carried: true),
            "Returning" => PlanResponse("Ready", "StartSession", plan, null,
                active: new RollingPlanSession(session, occurrence, null, null, 2, false)),
            "Completed" => PlanResponse("Ready", "StartSession", plan, occurrence, started: true),
            "Rest" => PlanResponse("Rest", "Rest", plan, occurrence, rest: true),
            "Failed" => RetryResponse(),
            "Safety" => PlanResponse("Ready", "StartSession", plan, occurrence, safety: true),
            "NoFit" => PlanResponse("Unsolved", "ReviewConstraints", plan, null, noFit: true),
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
    }

    private static RollingPlanResolutionResponse PlanResponse(
        string outcome, string nextAction, Guid planId, Guid? occurrenceId, RollingPlanSession? active = null,
        bool rest = false, bool started = false, bool carried = false, bool safety = false, bool noFit = false)
    {
        var occurrences = occurrenceId is null
            ? (IReadOnlyList<RollingPlanOccurrenceDto>)[]
            : new[]
            {
                new RollingPlanOccurrenceDto(occurrenceId, null, Today, null, null, rest ? "Rest" : "Strength",
                    false, true, rest, started, carried,
                    carried ? "CarriedPriority" : rest ? "Rest" : started ? "Started" : "Scheduled",
                    rest ? null : 3, "Keep", rest ? RollingPlanReason.ExplicitRest : RollingPlanReason.PlanCurrent)
            };
        var reasons = noFit
            ? new[] { RollingPlanReason.NoEligibleContent }
            : new[] { rest ? RollingPlanReason.ExplicitRest : RollingPlanReason.PlanCurrent };
        return new RollingPlanResolutionResponse(RollingPlanContract.Version, outcome, nextAction, reasons,
            false, planId, Guid.NewGuid(), 1, Today, TimeZoneInfo.Local.Id, null, null, null, null,
            rest ? RollingPlanDiagnosticCode.Rest : RollingPlanDiagnosticCode.Resolved)
        {
            CatalogVersion = "rolling-catalog-1",
            EvidenceFingerprint = "rolling-evidence-1",
            IsReadOnly = true,
            SessionStarted = false,
            Occurrences = occurrences,
            ActiveSession = active,
            RequiresSafetyReview = safety
        };
    }

    private static RollingPlanResolutionResponse RetryResponse() => new(
        RollingPlanContract.Version, RollingPlanResolutionOutcome.ServiceUnavailable, "Retry",
        [RollingPlanReason.StaleEvidenceVersion], true, null, null, null, Today, TimeZoneInfo.Local.Id,
        null, null, null, null, RollingPlanDiagnosticCode.StoreUnavailable)
    {
        CatalogVersion = "rolling-catalog-1",
        EvidenceFingerprint = "rolling-evidence-1",
        IsReadOnly = true,
        SessionStarted = false,
        Occurrences = []
    };

    private static RollingPlanGatewayContext Context() =>
        new(true, "rolling-catalog-1", "rolling-evidence-1", true, 1, "UTC");

    [Theory]
    [InlineData(RollingSetupNeed.Equipment, "Workout_FirstSetup_Title", "Workout_FirstSetup_Action")]
    [InlineData(RollingSetupNeed.NotOpenYet, "Workout_FirstSetup_NotOpenTitle", "Workout_FirstSetup_NotOpenAction")]
    public async Task ANewAccountIsAskedToSetUpHerWeekOnTodayAndTrain(string need, string title, string action)
    {
        var account = Guid.NewGuid();
        var response = FirstSetupCopyTests.Refused(new RollingPlanSetupDto(need, [DayOfWeek.Monday], 45, []));
        var today = await LoadTodayAsync(response, account);
        var train = await LoadTrainAsync(response, account);

        Assert.Equal(title, today.ReadySessionTitle);
        Assert.Equal(title, train.ReadySessionTitle);
        Assert.Equal((false, true), (today.ShowTodaySessionEyebrow, today.ShowTodayStatusBody));
        Assert.Equal(action, today.ReadyPrimaryActionText);
        Assert.Equal(action, train.ReadyPrimaryActionText);
        Assert.True(train.IsTrainFirstSetup);
        Assert.Single(train.FirstSetupDays);
        Assert.False(train.HasTrainSafeStatus);
    }

    private static async Task<DashboardViewModel> LoadTodayAsync(
        RollingPlanResolutionResponse response, Guid account, DashboardOverviewResponse? summary = null,
        List<string>? opened = null, WorkoutStartIntent? startIntent = null, WorkoutOverviewResponse? week = null,
        WorkoutSessionCopies? copies = null)
    {
        var gateway = new StubRollingGateway(() => response);
        var dayId = response.Occurrences?.Where(item => !item.IsRest && item.OccurrenceId is not null)
            .Select(item => WorkoutSessionActionRule.ToLegacyIdentifier(item.OccurrenceId!.Value))
            .FirstOrDefault() ?? 0;
        var overview = summary ?? (AdaptivePhaseContextTests.DashboardSummary("Luteal") with
        {
            WorkoutTitle = string.Empty,
            WorkoutDayId = dayId
        });
        var viewModel = new DashboardViewModel(
            new StubDashboard(overview),
            new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            new AdaptivePhaseContextTests.NoopDailyCheckInUseCase(),
            new CyclePhaseProjectionUseCase(),
            new AdaptivePhaseContextTests.NoopProfileUnitsUseCase(),
            () => Task.CompletedTask,
            () => { opened?.Add("train"); return Task.CompletedTask; },
            day => { opened?.Add($"session:{day}"); return Task.CompletedTask; },
            () => Task.CompletedTask,
            () => { },
            startIntent: startIntent,
            rollingGateway: gateway,
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(account),
            rollingContextProvider: Context,
            readSavedWeekAsync: _ => Task.FromResult(week),
            sessionCopies: copies);
        await viewModel.LoadDataCommand.ExecuteAsync(null);
        return viewModel;
    }

    private static async Task<WorkoutViewModel> LoadTrainAsync(RollingPlanResolutionResponse response, Guid account,
        Func<ResolveWorkoutPlanRequest, RollingPlanResolutionResponse>? adjust = null,
        List<int>? opened = null, WorkoutStartIntent? startIntent = null)
    {
        var gateway = new StubRollingGateway(() => response, adjust);
        var viewModel = new WorkoutViewModel(
            new StubWorkoutOverview(),
            new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            openWorkoutSessionAsync: day => { opened?.Add(day); return Task.CompletedTask; },
            rollingGateway: gateway,
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(account),
            rollingContextProvider: Context,
            startIntent: startIntent);
        await viewModel.LoadDataCommand.ExecuteAsync(null);
        return viewModel;
    }

    private sealed class StubDashboard(DashboardOverviewResponse summary) : IDashboardOverviewUseCase
    {
        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request, CancellationToken ct = default) =>
            Task.FromResult(summary);

        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubWorkoutOverview : IWorkoutOverviewUseCase
    {
        public Task<WorkoutOverviewResponse> LoadAsync(WorkoutOverviewRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkoutOverviewResponse("Week", string.Empty, [], [], []));

        public Task RescheduleAsync(RescheduleWorkoutDayRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SetSessionOptionalAsync(SetWorkoutSessionOptionalRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubRollingGateway(Func<RollingPlanResolutionResponse> handler,
        Func<ResolveWorkoutPlanRequest, RollingPlanResolutionResponse>? adjust = null) : IRollingPlanGateway
    {
        public Task<RollingPlanResolutionResponse> ResolveAsync(Guid accountId, ResolveWorkoutPlanRequest request,
            CancellationToken cancellationToken = default) => Task.FromResult(handler());

        public Task<RollingPlanResolutionResponse> AdjustOccurrenceAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, CancellationToken cancellationToken = default) =>
            adjust is null
                ? throw new InvalidOperationException("No adjustment expected.")
                : Task.FromResult(adjust(request));

        public Task<RollingPlanResolutionResponse> ResolveOrLoadCachedAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, RollingPlanGatewayContext context,
            CancellationToken cancellationToken = default) => Task.FromResult(handler());
    }
}
