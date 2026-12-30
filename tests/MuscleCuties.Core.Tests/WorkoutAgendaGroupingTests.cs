using System.Globalization;
using MuscleCuties.UI.Models.UI.Workout;
using Xunit;

namespace MuscleCuties.Core.Tests;

// The Train agenda must keep a paired day together and keep an off-schedule session visible.
public sealed class WorkoutAgendaGroupingTests
{
    private static readonly DateTime Monday = new(2026, 12, 7);

    [Fact]
    public void TwoSessionsOnOneDayStayOneGroupInVisibleOrder()
    {
        var schedule = new FakeDay(10, Monday, isToday: true, sessionIds: [11, 12]);
        var sessions = new[]
        {
            new FakeSession(11, "MON", true),
            new FakeSession(12, "MON", false)
        };

        var groups = WorkoutAgendaGrouping.Build(sessions, [schedule]);

        var group = Assert.Single(groups);
        Assert.Same(schedule, group.Day);
        Assert.Equal([11, 12], group.Sessions.Select(session => session.WorkoutDayId));
        Assert.False(group.AllCompleted);
        Assert.Equal("Workout_Overview_Status_Today", group.StatusKey);
    }

    [Fact]
    public void OffScheduleSessionKeepsItsOwnFallbackGroupAfterTheCalendar()
    {
        var schedule = new FakeDay(10, Monday, isToday: false, sessionIds: [11]);
        var sessions = new[]
        {
            new FakeSession(99, "FRI", false),
            new FakeSession(11, "MON", true)
        };

        var groups = WorkoutAgendaGrouping.Build(sessions, [schedule]);

        Assert.Equal(2, groups.Count);
        Assert.Same(schedule, groups[0].Day);
        Assert.Equal([11], groups[0].Sessions.Select(session => session.WorkoutDayId));
        Assert.True(groups[0].AllCompleted);
        Assert.Equal("Workout_Overview_Status_Completed", groups[0].StatusKey);

        Assert.Null(groups[1].Day);
        Assert.Equal("FRI", groups[1].FallbackDayLabel);
        Assert.Equal([99], groups[1].Sessions.Select(session => session.WorkoutDayId));
        Assert.False(groups[1].AllCompleted);
        Assert.Equal("Workout_Overview_Status_Upcoming", groups[1].StatusKey);
    }

    [Fact]
    public void AllSessionsCompletedMakesTheDayCompleted()
    {
        var schedule = new FakeDay(10, Monday, isToday: true, sessionIds: [11, 12]);
        var sessions = new[]
        {
            new FakeSession(11, "MON", true),
            new FakeSession(12, "MON", true)
        };

        var group = Assert.Single(WorkoutAgendaGrouping.Build(sessions, [schedule]));

        Assert.True(group.AllCompleted);
        Assert.Equal("Workout_Overview_Status_Completed", group.StatusKey);
    }

    [Fact]
    public void MissedWeekdayStaysAbsentAndReturnSessionKeepsItsGroupAcrossWeekBoundary()
    {
        var monday = new DateTime(2026, 12, 7);
        var thursday = new DateTime(2026, 12, 10);
        var saturday = new DateTime(2026, 12, 12);
        var nextMonday = new DateTime(2026, 12, 14);
        var schedule = new IWorkoutAgendaScheduleDay[]
        {
            new FakeDay(20, nextMonday, isToday: false, sessionIds: [33]),
            new FakeDay(10, monday, isToday: false, sessionIds: [11]),
            new FakeDay(40, thursday, isToday: false, sessionIds: [44]),
            new FakeDay(30, saturday, isToday: true, sessionIds: [22])
        };
        var sessions = new IWorkoutAgendaSession[]
        {
            new FakeSession(33, "MON", false),
            new FakeSession(22, "SAT", false),
            new FakeSession(11, "MON", true)
        };

        var groups = WorkoutAgendaGrouping.Build(sessions, schedule);

        Assert.Equal([monday, saturday, nextMonday], groups.Select(group => group.Day!.LocalDate));
        Assert.Equal([11, 22, 33], groups.Select(group => Assert.Single(group.Sessions).WorkoutDayId));
        Assert.Equal("Workout_Overview_Status_Completed", groups[0].StatusKey);
        Assert.Equal("Workout_Overview_Status_Today", groups[1].StatusKey);
        Assert.Equal("Workout_Overview_Status_Upcoming", groups[2].StatusKey);
        Assert.DoesNotContain(groups, group => group.Day?.WorkoutDayId == 40);
        Assert.DoesNotContain(groups, group => group.FallbackDayLabel == "THU");
        Assert.Equal(sessions.Length, groups.Sum(group => group.SessionCount));
        Assert.All(groups, group => Assert.NotNull(group.Day));
    }

    [Fact]
    public void ASelectedDayWithNoMatchingWorkoutDoesNotBorrowAnotherWeeksMonday()
    {
        var selected = new FakeDay(999, Monday.AddDays(7), isToday: false, sessionIds: []);
        var previousMonday = new FakeSession(10, "MON", false);
        var unrelated = new FakeSession(18, "SUN", false);
        Assert.Null(WorkoutAgendaGrouping.FeaturedSession([previousMonday, unrelated], selected, false, 10));
    }

    [Fact]
    public void RestDayDoesNotFeatureAnActiveWorkoutFromOutsideTheSelection()
    {
        var selected = new FakeDay(0, Monday.AddDays(7), isToday: false, sessionIds: []);
        var active = new FakeSession(10, "MON", false);
        Assert.Null(WorkoutAgendaGrouping.FeaturedSession([active], selected, true, 10));
    }

    [Fact]
    public void AnActiveWorkoutOnTheSelectedDayStaysResumable()
    {
        var selected = new FakeDay(11, Monday.AddDays(7), isToday: true, sessionIds: [11, 12]);
        var primary = new FakeSession(11, "MON", false);
        var active = new FakeSession(12, "MON", false);
        Assert.Same(active, WorkoutAgendaGrouping.FeaturedSession([primary, active], selected, false, 12));
    }

    [Fact]
    public void AnActiveWorkoutOnAnotherDayDoesNotReplaceTheSelectedDaysCard()
    {
        var selected = new FakeDay(11, Monday.AddDays(7), isToday: false, sessionIds: [11]);
        var previousMonday = new FakeSession(10, "MON", false);
        var exact = new FakeSession(11, "MON", false);
        Assert.Same(exact, WorkoutAgendaGrouping.FeaturedSession([previousMonday, exact], selected, false, 10));
    }

    [Fact]
    public void ACompanionCanFeatureIfItsPrimaryRowIsMissingButOnlyByMatchingId()
    {
        var selected = new FakeDay(11, Monday.AddDays(7), isToday: false, sessionIds: [11, 12]);
        var previousMonday = new FakeSession(10, "MON", false);
        var companion = new FakeSession(12, "MON", false);
        Assert.Same(companion, WorkoutAgendaGrouping.FeaturedSession([previousMonday, companion], selected, false, null));
    }

    [Fact]
    public void NoSelectedCalendarDayDoesNotInventAFeaturedWorkout()
    {
        var active = new FakeSession(10, "MON", false);
        Assert.Null(WorkoutAgendaGrouping.FeaturedSession([active], null, false, 10));
    }

    [Fact]
    public void ZeroSentinelNeverBecomesAFeaturedWorkout()
    {
        var selected = new FakeDay(0, Monday, isToday: true, sessionIds: [0]);
        var placeholder = new FakeSession(0, "MON", false);
        Assert.Null(WorkoutAgendaGrouping.FeaturedSession([placeholder], selected, false, 0));
    }

    [Fact]
    public void ExpandedWorkoutUsesExactIdAndKeepsItsCompanionAndLaterSessions()
    {
        var selected = new FakeDay(11, Monday, true, [11, 12]);
        var next = new FakeDay(13, Monday.AddDays(1), false, [13]);
        var first = new FakeSession(11, "MON", false);
        var activeCompanion = new FakeSession(12, "MON", false);
        var other = new FakeSession(13, "MON", false);
        var rows = WorkoutAgendaGrouping.ProjectWeek([first, activeCompanion, other], [selected, next], selected, activeCompanion, 12, true);

        Assert.Equal(2, rows.Count);
        Assert.True(rows[0].IsSelected);
        Assert.Same(activeCompanion, rows[0].InlineWorkout);
        Assert.Same(first, Assert.Single(rows[0].Sessions));
        Assert.False(rows[0].ShowsOtherResume);
        Assert.Same(other, Assert.Single(rows[1].Sessions));
    }

    [Fact]
    public void CategoryMismatchKeepsTheCalendarFocusAndExactActiveResume()
    {
        var selected = new FakeDay(11, Monday, true, [11, 12]);
        var strength = new FakeSession(11, "MON", false);
        var cardio = new FakeSession(12, "MON", false);
        var focus = WorkoutAgendaGrouping.FeaturedSession([strength, cardio], selected, false, 11);
        var row = Assert.Single(WorkoutAgendaGrouping.ProjectWeek([cardio], [selected], selected, focus, 11, false));

        Assert.Same(strength, row.InlineWorkout);
        Assert.False(row.ShowsOtherResume);
        Assert.Same(cardio, Assert.Single(row.Sessions));

        var differentDate = new FakeDay(21, Monday.AddDays(7), false, [21]);
        var mismatch = Assert.Single(WorkoutAgendaGrouping.ProjectWeek(
            [], [differentDate], differentDate, focus, 11, false));
        Assert.Null(mismatch.InlineWorkout);
        Assert.True(mismatch.ShowsOtherResume);
        Assert.False(mismatch.IsExplicitRest);
    }

    [Fact]
    public void SelectedRestDoesNotStartAndSeparateResumeOwnsTheOtherDaysExistingSession()
    {
        var wednesday = new FakeDay(16, Monday.AddDays(2), false, [16, 26]);
        var friday = new FakeDay(0, Monday.AddDays(4), false, [], isRestDay: true);
        var saturday = new FakeDay(0, Monday.AddDays(5), false, [], isRestDay: true);
        var active = new FakeSession(16, "WED", false);
        var otherHalf = new FakeSession(26, "WED", false);
        var rows = WorkoutAgendaGrouping.ProjectWeek([active, otherHalf], [wednesday, friday, saturday], friday, null, 16, true);

        Assert.True(rows[0].IsExplicitRest);
        Assert.Null(rows[0].InlineWorkout);
        Assert.True(rows[0].ShowsOtherResume);
        Assert.Same(saturday, rows[1].Day);
        Assert.Same(otherHalf, Assert.Single(rows[2].Sessions));
        Assert.DoesNotContain(rows.SelectMany(row => row.Sessions), row => row.WorkoutDayId == 16);
    }

    [Fact]
    public void FilteredOrUnknownDatesDoNotBecomeRestAndActiveResumeStillWorks()
    {
        var unknown = new FakeDay(0, Monday, false, []);
        var explicitRest = new FakeDay(0, Monday.AddDays(1), false, [], isRestDay: true);
        var row = Assert.Single(WorkoutAgendaGrouping.ProjectWeek([], [unknown, explicitRest], unknown, null, 35, false));
        Assert.True(row.IsSelected);
        Assert.False(row.IsExplicitRest);
        Assert.True(row.ShowsOtherResume);
        Assert.Null(row.InlineWorkout);
    }

    [Fact]
    public void NoDatedSelectionCannotHideAnUnfinishedWorkoutWhenFilterHasNoMatches()
    {
        var row = Assert.Single(WorkoutAgendaGrouping.ProjectWeek([], [], null, null, 35, false));
        Assert.Null(row.Day);
        Assert.True(row.ShowsOtherResume);
        Assert.False(row.IsExplicitRest);
        Assert.Empty(row.Sessions);
    }

    [Fact]
    public void RecentAndUpcomingWeekDatesRemainReachableAndInTheirRightOrder()
    {
        var preceding = new FakeDay(4, Monday, false, [4]);
        var selected = new FakeDay(5, Monday.AddDays(1), true, [5]);
        var following = new FakeDay(6, Monday.AddDays(2), false, [6]);
        var rows = WorkoutAgendaGrouping.ProjectWeek(
            [new FakeSession(4, "MON", true), new FakeSession(5, "TUE", false), new FakeSession(6, "WED", false)],
            [preceding, selected, following], selected, null, null, true);
        Assert.Equal([selected, following, preceding], rows.Select(row => row.Day));
    }

    [Fact]
    public void DateRangeUsesLocalMonthOrderAndDoesNotFabricateMissingDates()
    {
        var dates = new[] { new DateTime(2026, 12, 20), new DateTime(2026, 12, 14) };
        Assert.Equal("Dec 14–20", WorkoutAgendaGrouping.FormatWeekRange(dates, CultureInfo.GetCultureInfo("en-US")));
        Assert.StartsWith("14–20 ", WorkoutAgendaGrouping.FormatWeekRange(dates, CultureInfo.GetCultureInfo("ru-RU")));
        Assert.Null(WorkoutAgendaGrouping.FormatWeekRange([], CultureInfo.InvariantCulture));
        var crossYear = WorkoutAgendaGrouping.FormatWeekRange(
            [new DateTime(2026, 12, 28), new DateTime(2027, 1, 3)], CultureInfo.GetCultureInfo("en-US"));
        Assert.Contains("2026", crossYear);
        Assert.Contains("2027", crossYear);
    }

    private sealed record FakeSession(
        int WorkoutDayId,
        string DayLabel,
        bool IsCompleted,
        string SessionProgressText = "Workout_Overview_Status_Upcoming") : IWorkoutAgendaSession;

    private sealed class FakeDay : IWorkoutAgendaScheduleDay
    {
        public FakeDay(int workoutDayId, DateTime date, bool isToday, int[] sessionIds, bool isRestDay = false)
        {
            WorkoutDayId = workoutDayId;
            LocalDate = date;
            IsToday = isToday;
            IsRestDay = isRestDay;
            SessionWorkoutDayIds = sessionIds;
            CompanionWorkoutDayId = sessionIds.Length > 1 ? sessionIds[1] : null;
        }

        public int WorkoutDayId { get; }
        public int? CompanionWorkoutDayId { get; }
        public IReadOnlyList<int> SessionWorkoutDayIds { get; }
        public DateTime LocalDate { get; }
        public bool IsToday { get; }
        public bool IsRestDay { get; }
        public string DayLabel => "MON";
    }
}