using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
///     Reads the real overview from disposable PostgreSQL rows. These cases cover the storage
///     query and the write-boundary rule, not only the pure agenda builder.
/// </summary>
[Collection(DisposableDatabaseCollection.Name)]
public sealed class WorkoutStrengthStorageGuaranteeTests(DisposableDatabaseFixture fixture)
{
    private static readonly DateOnly StartMonday = new(2026, 12, 14);
    private static readonly DateOnly MissingWednesday = new(2026, 12, 16);
    private static readonly DateOnly FirstWednesday = new(2026, 12, 23);
    private static readonly DateOnly SecondWednesday = new(2026, 12, 30);

    [PostgresFact]
    public async Task StoredMissingWeekZeroDateStaysRestAndTheNextWednesdayHasOneCompletedSession()
    {
        var connection = await fixture.CreateCopyAsync("strength_exact_date");
        try
        {
            var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
            await using var database = new PostgresDbContext(options);
            var userId = await CreateUserAsync(database);
            var plan = AddPlan(database, userId);
            var first = AddDay(database, userId, plan.Id, FirstWednesday, weekIndex: 0);
            var second = AddDay(database, userId, plan.Id, SecondWednesday, weekIndex: 1);
            database.WorkoutLogs.Add(CompletedLog(userId, first));
            await database.SaveChangesAsync();

            var overview = await new PostgresWorkoutPlanAndSessionStore(database)
                .LoadOverviewAsync(userId, new WorkoutOverviewRequest(StartMonday), CancellationToken.None);

            var missing = overview.Schedule.Single(entry => entry.Date == MissingWednesday);
            Assert.True(missing.IsRestDay);
            Assert.Null(missing.Sessions);

            var firstEntry = overview.Schedule.Single(entry => entry.Date == FirstWednesday);
            Assert.True(firstEntry.IsCompleted);
            var firstSession = Assert.Single(firstEntry.Sessions!);
            Assert.True(firstSession.IsCompleted);

            var secondEntry = overview.Schedule.Single(entry => entry.Date == SecondWednesday);
            Assert.Single(secondEntry.Sessions!);
            Assert.False(secondEntry.Sessions![0].IsCompleted);

            Assert.All(overview.Schedule,
                entry => Assert.True((entry.Sessions?.Count ?? 0) <= 1,
                    $"{entry.Date:yyyy-MM-dd} has {entry.Sessions?.Count ?? 0} sessions."));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task StoredDuplicateStrengthRowsOnOneDateReadAsOneCompletedSession()
    {
        var connection = await fixture.CreateCopyAsync("strength_duplicate");
        try
        {
            var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
            await using var database = new PostgresDbContext(options);
            var userId = await CreateUserAsync(database);
            var plan = AddPlan(database, userId);
            var completed = AddDay(database, userId, plan.Id, MissingWednesday, weekIndex: 0);
            var duplicate = AddDay(database, userId, plan.Id, MissingWednesday, weekIndex: 0, dayOrder: 2);
            database.WorkoutLogs.Add(CompletedLog(userId, completed));
            await database.SaveChangesAsync();

            var overview = await new PostgresWorkoutPlanAndSessionStore(database)
                .LoadOverviewAsync(userId, new WorkoutOverviewRequest(StartMonday), CancellationToken.None);

            var entry = overview.Schedule.Single(item => item.Date == MissingWednesday);
            var session = Assert.Single(entry.Sessions!);
            Assert.True(session.IsCompleted);
            Assert.Equal(PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(completed.Id),
                session.WorkoutDayId);
            Assert.Single(overview.Workouts, item => !item.IsRestDay);
            Assert.DoesNotContain(overview.Workouts,
                item => item.WorkoutDayId == PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(duplicate.Id));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task StoredCompletedStrengthSessionDefersSameDayPromotion()
    {
        var connection = await fixture.CreateCopyAsync("strength_promotion");
        try
        {
            var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
            await using var database = new PostgresDbContext(options);
            var userId = await CreateUserAsync(database);
            var plan = AddPlan(database, userId);
            var today = new DateOnly(2026, 12, 31);
            var day = AddDay(database, userId, plan.Id, today, weekIndex: 0);
            var now = DateTime.UtcNow;
            database.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                PlannedWorkoutDayId = day.Id,
                WorkoutName = day.Name,
                StartedAt = now,
                CompletedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            });
            await database.SaveChangesAsync();

            var order = await new PostgresAcceptStrengthPlanProposalStoreV020(database)
                .FindProvenSameDayPromotionOrderAsync(userId, plan.Id, today,
                    [new MixedActivityScheduleSessionV020((int)WorkoutActivityType.GeneralStrength,
                        today.DayOfWeek, 30, false, day.DayOrder)], CancellationToken.None);

            Assert.Null(order);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task RetiredInProgressStrengthDayCannotHideTheActivePlanCard()
    {
        var connection = await fixture.CreateCopyAsync("strength_retired_resume");
        try
        {
            var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
            await using var database = new PostgresDbContext(options);
            var userId = await CreateUserAsync(database);
            var activePlan = AddPlan(database, userId);
            var activeDay = AddDay(database, userId, activePlan.Id, MissingWednesday, weekIndex: 0);
            var retiredPlan = AddPlan(database, userId, isActive: false);
            var retiredDay = AddDay(database, userId, retiredPlan.Id, MissingWednesday, weekIndex: 0);
            var now = DateTime.UtcNow;
            database.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                PlannedWorkoutDayId = retiredDay.Id,
                WorkoutName = retiredDay.Name,
                StartedAt = now,
                CompletedAt = null,
                CreatedAt = now,
                UpdatedAt = now
            });
            await database.SaveChangesAsync();

            var overview = await new PostgresWorkoutPlanAndSessionStore(database)
                .LoadOverviewAsync(userId, new WorkoutOverviewRequest(StartMonday), CancellationToken.None);

            var entry = overview.Schedule.Single(item => item.Date == MissingWednesday);
            var session = Assert.Single(entry.Sessions!);
            Assert.Equal(PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(activeDay.Id), session.WorkoutDayId);
            Assert.NotNull(overview.InProgressWorkout);
            Assert.Equal(PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(retiredDay.Id),
                overview.InProgressWorkout!.WorkoutDayId);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task NullDateRowInALaterWeekDoesNotFillAnEarlierWeek()
    {
        var connection = await fixture.CreateCopyAsync("strength_legacy_week");
        try
        {
            var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
            await using var database = new PostgresDbContext(options);
            var userId = await CreateUserAsync(database);
            var plan = AddPlan(database, userId);
            var laterWeek = AddLegacyDay(database, userId, plan.Id, weekIndex: 1);
            await database.SaveChangesAsync();

            var overview = await new PostgresWorkoutPlanAndSessionStore(database)
                .LoadOverviewAsync(userId, new WorkoutOverviewRequest(StartMonday), CancellationToken.None);

            var missing = overview.Schedule.Single(item => item.Date == MissingWednesday);
            Assert.True(missing.IsRestDay);
            Assert.Null(missing.Sessions);

            var later = overview.Schedule.Single(item => item.Date == FirstWednesday);
            var session = Assert.Single(later.Sessions!);
            Assert.Equal(PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(laterWeek.Id), session.WorkoutDayId);
            Assert.All(overview.Schedule,
                entry => Assert.True((entry.Sessions?.Count ?? 0) <= 1,
                    $"{entry.Date:yyyy-MM-dd} has {entry.Sessions?.Count ?? 0} sessions."));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task LegacyNullDateDuplicateStrengthRowsReadAsOne()
    {
        var connection = await fixture.CreateCopyAsync("strength_legacy_duplicate");
        try
        {
            var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
            await using var database = new PostgresDbContext(options);
            var userId = await CreateUserAsync(database);
            var plan = AddPlan(database, userId);
            var completed = AddLegacyDay(database, userId, plan.Id, weekIndex: 0);
            var duplicate = AddLegacyDay(database, userId, plan.Id, weekIndex: 0, dayOrder: 2);
            database.WorkoutLogs.Add(new WorkoutLogRecord
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                WorkoutDayId = completed.Id,
                Date = MissingWednesday,
                CompletionPercent = 100,
                CreatedAt = DateTime.UtcNow
            });
            await database.SaveChangesAsync();

            var overview = await new PostgresWorkoutPlanAndSessionStore(database)
                .LoadOverviewAsync(userId, new WorkoutOverviewRequest(StartMonday), CancellationToken.None);

            var entry = overview.Schedule.Single(item => item.Date == MissingWednesday);
            var session = Assert.Single(entry.Sessions!);
            Assert.True(session.IsCompleted);
            Assert.Equal(PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(completed.Id), session.WorkoutDayId);
            Assert.DoesNotContain(overview.Workouts,
                item => item.WorkoutDayId == PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(duplicate.Id));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    private static async Task<Guid> CreateUserAsync(PostgresDbContext database)
    {
        var userId = Guid.CreateVersion7();
        var now = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"strength-storage-{userId:N}@example.invalid",
            Username = $"strength_{userId.ToString("N")[^10..]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now,
            IsOnboardingComplete = true
        });
        database.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TimeZoneId = TimeZoneInfo.Utc.Id,
            TimeZoneVersion = 1,
            BaselineExperience = TrainingExperienceLevel.Intermediate,
            EffectiveExperience = TrainingExperienceLevel.Intermediate
        });
        await database.SaveChangesAsync();
        return userId;
    }

    private static WorkoutPlanRecord AddPlan(PostgresDbContext database, Guid userId, bool isActive = true)
    {
        var plan = new WorkoutPlanRecord
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Name = "Synthetic strength plan",
            IsActive = isActive,
            CyclePhaseTarget = "Follicular",
            CreatedAt = DateTime.UtcNow
        };
        database.WorkoutPlans.Add(plan);
        return plan;
    }

    private static WorkoutDayRecord AddLegacyDay(PostgresDbContext database, Guid userId, Guid planId,
        int weekIndex, int dayOrder = 1)
    {
        var day = new WorkoutDayRecord
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            WorkoutPlanId = planId,
            Date = null,
            DayOfWeek = (int)DayOfWeek.Wednesday,
            WeekIndex = weekIndex,
            DayOrder = dayOrder,
            ActivityTypeId = null,
            WorkoutType = "Strength",
            Name = "Legacy strength training",
            PlannedMainDurationMinutes = 56
        };
        database.WorkoutDays.Add(day);
        return day;
    }

    private static WorkoutDayRecord AddDay(PostgresDbContext database, Guid userId, Guid planId,
        DateOnly date, int weekIndex, int dayOrder = 1)
    {
        var day = new WorkoutDayRecord
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            WorkoutPlanId = planId,
            Date = date,
            DayOfWeek = (int)date.DayOfWeek,
            WeekIndex = weekIndex,
            DayOrder = dayOrder,
            ActivityTypeId = (int)WorkoutActivityType.GeneralStrength,
            WorkoutType = "Strength",
            Name = "General strength training",
            PlannedMainDurationMinutes = 56
        };
        database.WorkoutDays.Add(day);
        return day;
    }

    private static WorkoutLogRecord CompletedLog(Guid userId, WorkoutDayRecord day) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        WorkoutDayId = day.Id,
        Date = day.Date!.Value,
        CompletionPercent = 100,
        CreatedAt = DateTime.UtcNow
    };
}
