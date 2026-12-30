using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// Rows written before planning_slot_id was populated have no slot. Such a day must still start: the
/// occurrence projection treats the row's own identity as its slot instead of refusing the start.
/// </summary>
public sealed class LegacyPlanningSlotStartTests
{
    [PostgresFact]
    public async Task StartSucceedsForStrengthDayWhoseExerciseRowHasNoPlanningSlot()
    {
        var connectionString = TestPostgresConnection.Require("mc_test_");
        await using var database = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(connectionString).Options);
        var userId = Guid.CreateVersion7();
        var nowUtc = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(nowUtc);
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"legacy-slot-{userId:N}@example.invalid",
            Username = $"lgs_{userId.ToString("N")[..10]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc,
            IsOnboardingComplete = true
        });
        database.UserProfiles.Add(new UserProfileRecord
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Name = "Legacy Tester",
            Height = 170m,
            Weight = 64m,
            Goal = "BuildMuscle",
            WeightGoalPace = "Maintain",
            TrainingExperienceLevel = "Intermediate",
            WorkoutDaysPerWeek = 3,
            CycleLength = 28,
            EquipmentLevel = "FullGym",
            PreferredWorkoutActivityTypes = "HighVolumeStrength",
            UpdatedAt = nowUtc
        });
        database.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TimeZoneId = TimeZoneInfo.Utc.Id,
            TimeZoneVersion = 1
        });
        var planId = Guid.CreateVersion7();
        var dayId = Guid.CreateVersion7();
        var exerciseId = await database.Exercises.AsNoTracking().OrderBy(exercise => exercise.Id)
            .Select(exercise => exercise.Id).FirstAsync();
        database.WorkoutPlans.Add(new WorkoutPlanRecord
        {
            Id = planId,
            UserId = userId,
            Name = "Synthetic legacy plan",
            IsActive = true,
            CyclePhaseTarget = "Follicular",
            CreatedAt = nowUtc
        });
        database.WorkoutDays.Add(new WorkoutDayRecord
        {
            Id = dayId,
            UserId = userId,
            WorkoutPlanId = planId,
            DayOfWeek = (int)today.DayOfWeek,
            WeekIndex = 0,
            Date = today,
            WorkoutType = "Strength",
            Name = "Synthetic strength"
        });
        database.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            WorkoutDayId = dayId,
            ExerciseId = exerciseId,
            Sets = 3,
            Reps = 10,
            PlanningSessionIndex = null,
            PlanningSlotId = null
        });
        await database.SaveChangesAsync();

        try
        {
            var sessionId = Guid.NewGuid();
            var activeStore = new PostgresWorkoutActiveSessionStore(database, new PostgresIdempotencyExecutor(), TimeProvider.System);
            var started = await activeStore.StartSessionAsync(userId, new StartWorkoutSessionCommand(
                sessionId.ToString("N"), sessionId, "Synthetic workout", nowUtc, PlannedWorkoutDayId:
                    PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(dayId)), CancellationToken.None);
            Assert.NotNull(started);
            Assert.True(await database.WorkoutSessionLogs.AsNoTracking()
                .AnyAsync(session => session.UserId == userId && session.Id == sessionId));
        }
        finally
        {
            await database.Users.Where(u => u.Id == userId).ExecuteDeleteAsync();
        }
    }
}
