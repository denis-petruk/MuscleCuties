using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using Xunit;

namespace MuscleCuties.Registration.Tests;

/// <summary>
///     A Train week shows at most one strength session per date. These tests build the real
///     overview, then group it with the same agenda grouping the screen uses, so the proof is
///     made at the day-header level instead of only on raw schedule entries.
/// </summary>
public sealed class WorkoutAgendaStrengthTests
{
    private static readonly DateOnly StartMonday = new(2026, 12, 14);
    private static readonly DateOnly Today = new(2026, 12, 23);
    private static readonly DateOnly MissingWednesday = new(2026, 12, 16);
    private static readonly DateOnly FirstWednesday = new(2026, 12, 23);
    private static readonly DateOnly SecondWednesday = new(2026, 12, 30);
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid PlanId = Guid.NewGuid();

    [Fact]
    public void MissingPlanDateIsRestAndTheNextWednesdayCarriesOneCompletedStrengthCard()
    {
        var first = Day(FirstWednesday, weekIndex: 0);
        var second = Day(SecondWednesday, weekIndex: 1);
        var days = new[] { first, second };

        var overview = Build(days, [CompletedLog(first)]);
        var groups = Agenda(overview);

        var missing = overview.Schedule.Single(entry => entry.Date == MissingWednesday);
        Assert.True(missing.IsRestDay);
        Assert.Null(missing.Sessions);
        Assert.DoesNotContain(groups, group => group.Day?.LocalDate == missing.Date.ToDateTime(TimeOnly.MinValue));

        var firstGroup = groups.Single(group => group.Day?.LocalDate == FirstWednesday.ToDateTime(TimeOnly.MinValue));
        Assert.Equal(1, firstGroup.SessionCount);
        Assert.Equal(1, firstGroup.CompletedCount);
        Assert.True(firstGroup.AllCompleted);
        Assert.Equal("Workout_Overview_Status_Completed", firstGroup.StatusKey);
        Assert.True(firstGroup.Sessions[0].IsCompleted);

        var secondGroup = groups.Single(group => group.Day?.LocalDate == SecondWednesday.ToDateTime(TimeOnly.MinValue));
        Assert.Equal(1, secondGroup.SessionCount);
        Assert.Equal(0, secondGroup.CompletedCount);
        Assert.False(secondGroup.AllCompleted);
        Assert.False(secondGroup.Sessions[0].IsCompleted);

        Assert.All(groups, group => Assert.True(group.SessionCount <= 1,
            $"{group.Day?.LocalDate:yyyy-MM-dd} carries {group.SessionCount} strength cards."));
    }

    [Fact]
    public void TwoStoredStrengthDaysOnOneDateReachTheAgendaAsOneCompletedCard()
    {
        var completed = Day(MissingWednesday, weekIndex: 0);
        var duplicate = Day(MissingWednesday, weekIndex: 0, dayOrder: 2);
        var days = new[] { completed, duplicate };

        var overview = Build(days, [CompletedLog(completed)]);
        var groups = Agenda(overview);

        var date = overview.Schedule.Single(entry => entry.Date == MissingWednesday);
        var session = Assert.Single(date.Sessions!);
        Assert.True(session.IsCompleted);
        Assert.Equal(ToStableId(completed.Id), session.WorkoutDayId);
        Assert.Single(overview.Workouts, entry => !entry.IsRestDay);
        Assert.DoesNotContain(ToStableId(duplicate.Id), overview.Workouts.Select(entry => entry.WorkoutDayId));

        var group = groups.Single(group => group.Day?.LocalDate == MissingWednesday.ToDateTime(TimeOnly.MinValue));
        Assert.Equal(1, group.SessionCount);
        Assert.Equal(1, group.CompletedCount);
        Assert.True(group.AllCompleted);
        Assert.All(groups, candidate => Assert.True(candidate.SessionCount <= 1,
            $"{candidate.Day?.LocalDate:yyyy-MM-dd} carries {candidate.SessionCount} strength cards."));
    }

    [Fact]
    public void ScheduleValidationRejectsTwoStrengthSessionsOnOneWeekday()
    {
        var sessions = new[]
        {
            new WorkoutScheduleValidationSession(DayOfWeek.Wednesday,
                WorkoutActivityType.GeneralStrength, IsHard: true),
            new WorkoutScheduleValidationSession(DayOfWeek.Wednesday,
                WorkoutActivityType.HighVolumeStrength, IsHard: true)
        };

        var reasons = WorkoutScheduleValidationRule.Validate(sessions, requireStrengthMuscles: false);

        Assert.Contains(WorkoutScheduleValidationRule.MultipleStrengthSessions, reasons);
    }

    [Fact]
    public void PromotionAfterTheOnlyCompletedSessionDefersToALaterDate()
    {
        var existing = new[]
        {
            new PromotionExistingWorkout(WorkoutActivityType.GeneralStrength, 1, Completed: true,
                InProgress: false, BelongsToCurrentPlan: true)
        };
        var proposed = new[] { new PromotionProposedWorkout(WorkoutActivityType.GeneralStrength, 1) };

        Assert.Null(PromotionSameDayBoundaryRule.FindSuccessorOrder(existing, proposed));
    }

    [Fact]
    public void PromotionAfterACompletedSessionUsesTheNextSessionOnTheSameDay()
    {
        var existing = new[]
        {
            new PromotionExistingWorkout(WorkoutActivityType.GeneralStrength, 1, Completed: true,
                InProgress: false, BelongsToCurrentPlan: true),
            new PromotionExistingWorkout(WorkoutActivityType.Yoga, 2, Completed: false,
                InProgress: false, BelongsToCurrentPlan: true)
        };
        var proposed = new[]
        {
            new PromotionProposedWorkout(WorkoutActivityType.GeneralStrength, 1),
            new PromotionProposedWorkout(WorkoutActivityType.Yoga, 2)
        };

        Assert.Equal(2, PromotionSameDayBoundaryRule.FindSuccessorOrder(existing, proposed));
    }

    private static WorkoutOverviewResponse Build(
        IReadOnlyList<WorkoutDayRecord> days,
        IReadOnlyList<WorkoutLogRecord> logs) =>
        PostgresWorkoutPlanAndSessionStore.WorkoutOverviewBuilder.Build(
            "Mixed activity plan",
            "Follicular",
            StartMonday,
            Today,
            days,
            days,
            new Dictionary<Guid, IReadOnlyList<WorkoutDayExerciseRecord>>(),
            new Dictionary<int, Exercise>(),
            logs,
            null);

    private static IReadOnlyList<WorkoutAgendaGroupPlan> Agenda(WorkoutOverviewResponse overview)
    {
        var sessions = overview.Workouts
            .Where(entry => !entry.IsRestDay)
            .Select(entry => (IWorkoutAgendaSession)new AgendaSession(
                entry.WorkoutDayId,
                entry.DayLabel,
                entry.IsCompleted,
                entry.IsCompleted
                    ? "Workout_Overview_Status_Completed"
                    : "Workout_Overview_Status_Upcoming"))
            .ToArray();
        var schedule = overview.Schedule
            .Select(entry => (IWorkoutAgendaScheduleDay)new AgendaScheduleDay(
                entry.WorkoutDayId,
                entry.CompanionWorkoutDayId,
                entry.Sessions?.Select(session => session.WorkoutDayId).ToArray() ?? [],
                entry.Date.ToDateTime(TimeOnly.MinValue),
                entry.IsToday,
                entry.DayLabel))
            .ToArray();
        return WorkoutAgendaGrouping.Build(sessions, schedule);
    }

    private static WorkoutDayRecord Day(DateOnly date, int weekIndex, int dayOrder = 1) => new()
    {
        Id = Guid.NewGuid(),
        UserId = UserId,
        WorkoutPlanId = PlanId,
        Date = date,
        DayOfWeek = (int)date.DayOfWeek,
        WeekIndex = weekIndex,
        DayOrder = dayOrder,
        ActivityTypeId = (int)WorkoutActivityType.GeneralStrength,
        WorkoutType = "Strength",
        Name = "General strength training",
        PlannedMainDurationMinutes = 56
    };

    private static WorkoutLogRecord CompletedLog(WorkoutDayRecord day) => new()
    {
        Id = Guid.NewGuid(),
        UserId = UserId,
        WorkoutDayId = day.Id,
        Date = day.Date!.Value,
        CompletionPercent = 100,
        CreatedAt = DateTime.UtcNow
    };

    private static int ToStableId(Guid id) =>
        PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(id);

    private sealed record AgendaSession(
        int WorkoutDayId,
        string DayLabel,
        bool IsCompleted,
        string SessionProgressText) : IWorkoutAgendaSession;

    private sealed record AgendaScheduleDay(
        int WorkoutDayId,
        int? CompanionWorkoutDayId,
        IReadOnlyList<int> SessionWorkoutDayIds,
        DateTime LocalDate,
        bool IsToday,
        string DayLabel) : IWorkoutAgendaScheduleDay;
}
