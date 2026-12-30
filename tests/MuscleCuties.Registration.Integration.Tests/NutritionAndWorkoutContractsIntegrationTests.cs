using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Dashboard;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Common;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.BatchAndCopy;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Diary;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Targets;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Archive;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Nutrition.BatchAndCopy;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using Npgsql;
using DiaryMealType = MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts.MealType;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class NutritionAndWorkoutContractsIntegrationTests
{
    private const string SyntheticDatabasePrefix = "mc_";
    private const int SyntheticStrengthSets = 3;
    private const int SyntheticStrengthRepetitions = 10;
    private const int TestWorkoutDaysPerWeek = 3;
    private const int TestCycleLengthDays = 28;
    private const int TestStrengthSessionDurationMinutes = WorkoutPreferencesRule.DefaultActivitySessionDurationMinutes;
    private const int SyntheticSessionDurationSeconds = 60;
    private const int SyntheticElapsedSessionMinutes = 2;
    private const long ExistingExperienceVersion = 7;
    private const long StaleAnswerVersion = 1;
    private const int InitialProposalVersion = 1;
    private const long InitialLeaseFence = 1;
    private const string ProposedStatus = "Proposed";
    private const string ExpiredStatus = "Expired";

    [PostgresFact]
    public async Task DashboardCombinesNutritionSourcesAndUsesOnlyTheActivePlanForCalendarDays()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(RequireLocalTestConnectionString()).Options;
        await using var database = new PostgresDbContext(options);
        var userId = Guid.NewGuid();
        var today = new DateOnly(2026, 11, 29);
        var now = today.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"dashboard-{userId:N}@example.invalid",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now
        });

        var nutritionDays = Enumerable.Range(0, 4).Select(offset => new DailyNutritionLogRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            LocalDate = today.AddDays(-offset),
            WaterIntakeMl = offset == 0 ? 1500 : 0,
            TotalCalories = offset <= 1 ? 100 : 0,
            IsDeleted = offset == 3,
            CreatedAt = now,
            UpdatedAt = now
        }).ToArray();
        database.DailyNutritionLogs.AddRange(nutritionDays);
        foreach (var log in new[] { nutritionDays[0], nutritionDays[2], nutritionDays[3] })
        {
            database.FoodItemEntries.Add(new FoodItemEntryRecord
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                DailyLogId = log.Id,
                LocalDate = log.LocalDate,
                Name = "Synthetic food",
                Calories = 240,
                IsDeleted = log.IsDeleted,
                LoggedAtTimestamp = now,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        foreach (var date in new[] { today, today.AddDays(-1) })
        {
            database.LoggedMeals.Add(new LoggedMealRecord
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Date = date,
                MealType = "Lunch",
                LoggedAt = now,
                CreatedAt = now
            });
        }

        var activePlanId = Guid.NewGuid();
        var retiredPlanId = Guid.NewGuid();
        database.WorkoutPlans.AddRange(
            new WorkoutPlanRecord { Id = activePlanId, UserId = userId, Name = "Active", IsActive = true, CreatedAt = now.AddDays(-1) },
            new WorkoutPlanRecord { Id = retiredPlanId, UserId = userId, Name = "Retired", CreatedAt = now });
        database.WorkoutDays.AddRange(
            new WorkoutDayRecord { Id = Guid.NewGuid(), UserId = userId, WorkoutPlanId = activePlanId, DayOfWeek = (int)DayOfWeek.Monday },
            new WorkoutDayRecord { Id = Guid.NewGuid(), UserId = userId, WorkoutPlanId = retiredPlanId, DayOfWeek = (int)DayOfWeek.Sunday });
        await database.SaveChangesAsync();

        try
        {
            var store = new PostgresDashboardOverviewStore(database,
                new PostgresNutritionTargetProjectionStore(database), TimeProvider.System);
            var overview = await store.LoadOverviewAsync(userId, today);
            Xunit.Assert.Equal(240f, overview.ConsumedCalories);
            Xunit.Assert.Equal(3, overview.NutritionStreakDays);
            Xunit.Assert.Equal($"{1.5f:F1} L", overview.HydrationConsumed);

            var calendar = await store.LoadCalendarAsync(userId, today.Year, today.Month, today);
            var days = calendar.Days.ToDictionary(day => day.Date);
            Xunit.Assert.True(days[today].HasMealLogged);
            Xunit.Assert.True(days[today.AddDays(-1)].HasMealLogged);
            Xunit.Assert.True(days[today.AddDays(-2)].HasMealLogged);
            Xunit.Assert.False(days[today.AddDays(-3)].HasMealLogged);
            Xunit.Assert.False(days[today].HasPlannedWorkout);
            Xunit.Assert.True(days[today.AddDays(1)].HasPlannedWorkout);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task MealFilteredCopyFindsRowsStoredInLowerCase()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(RequireLocalTestConnectionString()).Options;
        await using var database = new PostgresDbContext(options);
        var userId = Guid.NewGuid();
        var source = new DateOnly(2026, 11, 29);
        var target = source.AddDays(1);
        var now = source.ToDateTime(new TimeOnly(8, 0), DateTimeKind.Utc);
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"copy-{userId:N}@example.invalid",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now
        });
        var logs = new[] { source, target }.Select(date => new DailyNutritionLogRecord
        { Id = Guid.NewGuid(), UserId = userId, LocalDate = date, CreatedAt = now, UpdatedAt = now }).ToArray();
        database.DailyNutritionLogs.AddRange(logs);
        var replaced = Guid.NewGuid();
        foreach (var (log, id) in new[] { (logs[0], Guid.NewGuid()), (logs[1], replaced) })
        {
            database.FoodItemEntries.Add(new FoodItemEntryRecord
            {
                Id = id,
                UserId = userId,
                DailyLogId = log.Id,
                LocalDate = log.LocalDate,
                MealType = "lunch",
                Name = "Synthetic food",
                ServingSize = 1,
                ServingUnit = "serving",
                ServingsCount = 1,
                Calories = 240,
                LoggedAtTimestamp = now,
                CreatedAt = now,
                UpdatedAt = now
            });
        }
        await database.SaveChangesAsync();

        try
        {
            var store = new PostgresNutritionBatchAndCopyStore(database, new PostgresIdempotencyExecutor(), TimeProvider.System);
            var copied = await store.CopyAsync(userId,
                new CopyNutritionDiaryRequest(Guid.NewGuid().ToString("N"), source, target, DiaryMealType.Lunch),
                CancellationToken.None);
            Xunit.Assert.Equal(1, copied.CopiedCount);

            var sourceSnapshot = await store.ReadSnapshotAsync(userId, source, CancellationToken.None);
            var targetSnapshot = await store.ReadSnapshotAsync(userId, target, CancellationToken.None);
            await store.CommitPreviewedCopyAsync(userId, new CommitPreviewedNutritionCopyRequest(
                Guid.NewGuid().ToString("N"), source, target, DiaryMealType.Lunch, DiaryCopyModeDto.Overwrite,
                sourceSnapshot.Revision, targetSnapshot.Revision), CancellationToken.None);

            database.ChangeTracker.Clear();
            Xunit.Assert.True(await database.FoodItemEntries.AsNoTracking()
                .Where(row => row.Id == replaced).Select(row => row.IsDeleted).SingleAsync());
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task HiitCaptureRetriesExactRequestAndRollsBackRejectedConsumption()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(RequireLocalTestConnectionString()).Options;
        await using var database = new PostgresDbContext(options);
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"capture-{userId:N}@example.invalid",
            Username = $"cap_{userId.ToString("N")[..10]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now,
            IsOnboardingComplete = true
        });
        database.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        { Id = Guid.NewGuid(), UserId = userId, TimeZoneId = TimeZoneInfo.Utc.Id });
        await database.SaveChangesAsync();
        try
        {
            var captureStore = new PostgresHiitEvidenceCaptureStore(database, TimeProvider.System);
            var challenge = await captureStore.IssueAsync(userId, CancellationToken.None);
            var swimming = new ActivityEligibilityInputV020(MuscleCuties.UseCases.Features.Workout.Contracts.WorkoutActivityDto.Swimming);
            var weeks = Enumerable.Range(1, ActivityPrescriptionRule.HiitRequiredPriorWeeks)
                .Select(offset => new HiitAerobicWeekInputV020(offset, ActivityPrescriptionRule.HiitRequiredAerobicSessionsPerWeek)).ToArray();
            var request = new SaveActivityAnswersRequest(0, [swimming, swimming], new HiitEligibilityEvidenceInputV020(PreviousFourWeeksAerobicEvidence: weeks))
            {
                HiitUnderlyingCardioActivity = MuscleCuties.UseCases.Features.Workout.Contracts.WorkoutActivityDto.Cycling,
                HiitCaptureChallengeId = challenge.ChallengeId
            };
            var store = new PostgresStrengthPlanProposalStoreV020(database);
            var activeStore = new PostgresWorkoutActiveSessionStore(database, new PostgresIdempotencyExecutor(), TimeProvider.System);
            var sessionId = Guid.NewGuid();
            var start = new StartWorkoutSessionCommand(sessionId.ToString("N"), sessionId, "Synthetic HIIT", now,
                UnplannedActivity: MuscleCuties.UseCases.Features.Workout.Contracts.WorkoutActivityDto.Hiit);
            await Xunit.Assert.ThrowsAsync<WorkoutActivityNoLongerSafeException>(() =>
                activeStore.StartSessionAsync(userId, start, CancellationToken.None));
            await Xunit.Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAnswersAsync(userId, request, CancellationToken.None));
            database.ChangeTracker.Clear();
            Xunit.Assert.Null(await database.HiitEvidenceCaptureChallenges.AsNoTracking()
                .Where(row => row.Id == challenge.ChallengeId).Select(row => row.ConsumedAtUtc).SingleAsync());
            request = request with { ActivityEligibilityEvidence = [swimming] };
            var saved = await store.SaveAnswersAsync(userId, request, CancellationToken.None);
            var replay = await store.SaveAnswersAsync(userId, request, CancellationToken.None);
            Xunit.Assert.Equal(JsonSerializer.Serialize(saved), JsonSerializer.Serialize(replay));
            await Xunit.Assert.ThrowsAsync<WorkoutPlanningInputsChangedException>(() => store.SaveAnswersAsync(userId,
                request with { ActivityEligibilityEvidence = [] }, CancellationToken.None));
            await Xunit.Assert.ThrowsAsync<WorkoutActivityNoLongerSafeException>(() =>
                activeStore.StartSessionAsync(userId, start, CancellationToken.None));
            var planId = Guid.NewGuid();
            var dayId = Guid.NewGuid();
            var today = DateOnly.FromDateTime(now);
            database.WorkoutPlans.Add(new WorkoutPlanRecord
            {
                Id = planId,
                UserId = userId,
                Name = "Synthetic plan",
                IsActive = true,
                CyclePhaseTarget = "Follicular",
                CreatedAt = now
            });
            database.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = dayId,
                UserId = userId,
                WorkoutPlanId = planId,
                Date = today,
                DayOfWeek = (int)today.DayOfWeek,
                WorkoutType = "Cardio",
                Name = "Synthetic HIIT",
                ActivityTypeId = (int)WorkoutActivityType.Hiit
            });
            await database.SaveChangesAsync();
            var plannedStart = start with
            {
                UnplannedActivity = null,
                PlannedWorkoutDayId = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(dayId)
            };
            await activeStore.StartSessionAsync(userId, plannedStart, CancellationToken.None);
            await activeStore.CancelSessionAsync(userId, new CancelWorkoutSessionCommand("synthetic-cancel", sessionId), CancellationToken.None);
            await database.WorkoutAccountPlanningStates.Where(row => row.UserId == userId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.TimeZoneVersion, row => row.TimeZoneVersion + 1));
            var laterId = Guid.NewGuid();
            await Xunit.Assert.ThrowsAsync<WorkoutHiitHistoryConfirmationRequiredException>(() =>
                activeStore.StartSessionAsync(userId, plannedStart with { SessionId = laterId, IdempotencyKey = laterId.ToString("N") }, CancellationToken.None));
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task PendingRevisionDoesNotCreateFirstPlanAndDefersToLivePreview()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(RequireLocalTestConnectionString()).Options;
        await using var database = new PostgresDbContext(options);
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"revision-{userId:N}@example.invalid",
            Username = $"rev_{userId.ToString("N")[..10]}",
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
            BaselineExperience = TrainingExperienceLevel.Beginner,
            EffectiveExperience = TrainingExperienceLevel.Intermediate,
            PromotionPending = true
        });
        await database.SaveChangesAsync();
        try
        {
            var worker = new PostgresWorkoutPlanReconciler(database);
            Xunit.Assert.Equal(WorkoutReconciliationOutcome.NeedsReview, await worker.ReconcileAsync(userId));
            Xunit.Assert.False(await database.WorkoutPlans.AsNoTracking().AnyAsync(row => row.UserId == userId));
            Xunit.Assert.True((await database.WorkoutAccountPlanningStates.AsNoTracking()
                .SingleAsync(row => row.UserId == userId)).PromotionPending);

            database.WorkoutPlans.Add(new WorkoutPlanRecord
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Name = "Synthetic current plan",
                IsActive = true,
                CyclePhaseTarget = "Follicular",
                CreatedAt = now
            });
            database.WorkoutPlanProposalsV02.Add(new WorkoutPlanProposalV02Record
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                PlanId = Guid.NewGuid(),
                Status = "Proposed",
                RulesetVersion = StrengthPlanPreviewRule.RulesetVersion,
                TrainingPolicyVersion = StrengthPlanPreviewRule.Version,
                CreatedAtUtc = now,
                LeaseId = Guid.NewGuid(),
                LeaseFence = 1,
                LeaseExpiresAtUtc = now.Add(PlanningLifecycleRule.FiveMinuteLeaseDuration)
            });
            await database.SaveChangesAsync();
            Xunit.Assert.Equal(WorkoutReconciliationOutcome.Deferred, await worker.ReconcileAsync(userId));
            Xunit.Assert.Equal(WorkoutReconciliationOutcome.Deferred, await worker.ReconcileAsync(userId));
            Xunit.Assert.Single(await database.WorkoutPlans.AsNoTracking().Where(row => row.UserId == userId).ToListAsync());
            Xunit.Assert.True((await database.WorkoutAccountPlanningStates.AsNoTracking()
                .SingleAsync(row => row.UserId == userId)).PromotionPending);

            // Concurrent reconciliation and a second device takeover must leave the
            // durable revision pending while either device holds the live lease.
            var openId = await database.WorkoutPlanProposalsV02.AsNoTracking()
                .Where(row => row.UserId == userId).Select(row => row.Id).SingleAsync();
            await using var workerDb = new PostgresDbContext(options);
            await using var takeoverDb = new PostgresDbContext(options);
            var reconcileTask = new PostgresWorkoutPlanReconciler(workerDb).ReconcileAsync(userId);
            var takeoverTask = new PostgresStrengthPlanProposalStoreV020(takeoverDb)
                .TakeoverAsync(userId, openId, CancellationToken.None);
            await Task.WhenAll(reconcileTask, takeoverTask);
            Xunit.Assert.Equal(WorkoutReconciliationOutcome.Deferred, await reconcileTask);
            Xunit.Assert.Equal("Active", (await takeoverTask).Status);
            Xunit.Assert.True((await database.WorkoutAccountPlanningStates.AsNoTracking()
                .SingleAsync(row => row.UserId == userId)).PromotionPending);

            var openProposal = await database.WorkoutPlanProposalsV02.SingleAsync(row => row.UserId == userId);
            openProposal.Status = "Expired";
            openProposal.DecidedAtUtc = now;
            await database.SaveChangesAsync();
            // Missing accepted revision means no trusted inputs: never clear the pending work.
            Xunit.Assert.Equal(WorkoutReconciliationOutcome.NeedsReview, await worker.ReconcileAsync(userId));
            Xunit.Assert.Single(await database.WorkoutPlans.AsNoTracking().Where(row => row.UserId == userId).ToListAsync());
            Xunit.Assert.True((await database.WorkoutAccountPlanningStates.AsNoTracking()
                .SingleAsync(row => row.UserId == userId)).PromotionPending);
        }
        finally
        {
            await database.Users.Where(row => row.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task MealTypeInAnyCaseKeepsTheDiaryDayReadable()
    {
        var connectionString = RequireLocalTestConnectionString();
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options;
        await using var database = new PostgresDbContext(options);

        var userId = Guid.CreateVersion7();
        var nowUtc = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(nowUtc);
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"meal-case-{userId:N}@example.invalid",
            Username = $"case_{userId.ToString("N")[^10..]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc,
            IsOnboardingComplete = true
        });
        await database.SaveChangesAsync();

        try
        {
            var overviewStore = new PostgresNutritionOverviewStore(database, new PostgresNutritionTargetProjectionStore(database));
            var meals = new ServerNutritionOverviewUseCase(overviewStore);
            var diary = new PostgresNutritionDiaryStore(database, TimeProvider.System);
            var food = await overviewStore.CreateCustomFoodAsync(userId,
                new CreateCustomFoodRequest("Synthetic Carrot", 100f, "g", 41f, 1f, 10f, 0f), CancellationToken.None);
            MealIngredientInputDto[] ingredients =
                [new(food.FoodItemId, "Synthetic Carrot", 100f, 100f, "g", 41f, 1f, 10f, 0f, "Custom")];

            await meals.LogMealAsync(userId, new LogMealRequest(today, "breakfast", TimeSpan.FromHours(8), ingredients));

            var logged = Xunit.Assert.Single((await diary.GetDayAsync(userId, today, 10, null, CancellationToken.None)).Entries);
            Xunit.Assert.Equal(DiaryMealType.Breakfast, logged.MealType);
            var stored = await database.LoggedMeals.AsNoTracking().SingleAsync(meal => meal.UserId == userId);
            Xunit.Assert.Equal("Breakfast", stored.MealType);

            await meals.UpdateMealAsync(userId, new UpdateMealRequest(
                Xunit.Assert.NotNull(logged.LoggedMealId), today, "LUNCH", TimeSpan.FromHours(13), ingredients));
            stored = await database.LoggedMeals.AsNoTracking().SingleAsync(meal => meal.UserId == userId);
            Xunit.Assert.Equal("Lunch", stored.MealType);

            // A row stored before the write was normalised must not break the day read.
            await database.LoggedMeals.Where(meal => meal.UserId == userId)
                .ExecuteUpdateAsync(set => set.SetProperty(meal => meal.MealType, "dinner"));
            logged = Xunit.Assert.Single((await diary.GetDayAsync(userId, today, 10, null, CancellationToken.None)).Entries);
            Xunit.Assert.Equal(DiaryMealType.Dinner, logged.MealType);

            await Xunit.Assert.ThrowsAsync<ArgumentException>(() => meals.LogMealAsync(userId,
                new LogMealRequest(today, "brunch", TimeSpan.FromHours(10), ingredients)));
        }
        finally
        {
            await database.Users.Where(u => u.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task DiaryNamesTheCatalogFoodOnlyForASingleCatalogFoodMeal()
    {
        var connectionString = RequireLocalTestConnectionString();
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options;
        await using var database = new PostgresDbContext(options);

        var userId = Guid.CreateVersion7();
        var nowUtc = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(nowUtc);
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"food-code-{userId:N}@example.invalid",
            Username = $"code_{userId.ToString("N")[^10..]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc,
            IsOnboardingComplete = true
        });
        await database.SaveChangesAsync();

        try
        {
            var overviewStore = new PostgresNutritionOverviewStore(database, new PostgresNutritionTargetProjectionStore(database));
            var meals = new ServerNutritionOverviewUseCase(overviewStore);
            var diary = new PostgresNutritionDiaryStore(database, TimeProvider.System);
            var foods = await database.CatalogFoodItems.AsNoTracking().OrderBy(food => food.Id).Take(2).ToArrayAsync();
            var custom = await overviewStore.CreateCustomFoodAsync(userId,
                new CreateCustomFoodRequest("Synthetic Carrot", 100f, "g", 41f, 1f, 10f, 0f), CancellationToken.None);
            MealIngredientInputDto Ingredient(int id, string name) => new(id, name, 100f, 100f, "g", 41f, 1f, 10f, 0f, "Test");
            var first = Ingredient(foods[0].Id, foods[0].Name);

            await meals.LogMealAsync(userId, new LogMealRequest(today, "Breakfast", TimeSpan.FromHours(8), [first]));
            await meals.LogMealAsync(userId, new LogMealRequest(today, "Lunch", TimeSpan.FromHours(12),
                [first, Ingredient(foods[1].Id, foods[1].Name)]));
            await meals.LogMealAsync(userId, new LogMealRequest(today, "Snack", TimeSpan.FromHours(15),
                [Ingredient(custom.FoodItemId, "Synthetic Carrot")]));
            await meals.LogMealAsync(userId, new LogMealRequest(today, "Dinner", TimeSpan.FromHours(19),
                [first], "Synthetic concept", "Follicular"));

            var entries = (await diary.GetDayAsync(userId, today, 10, null, CancellationToken.None)).Entries;
            Xunit.Assert.Equal(4, entries.Count);
            Xunit.Assert.Equal(foods[0].SeedCode, Xunit.Assert.Single(entries, entry => entry.CatalogFoodSeedCode is not null).CatalogFoodSeedCode);
            Xunit.Assert.Equal(DiaryMealType.Breakfast, entries.Single(entry => entry.CatalogFoodSeedCode is not null).MealType);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    /// <summary>A retry can overlap the first request, and a UPC can come in its EAN form: still one food.</summary>
    [PostgresFact]
    public async Task OnePackageStoredByParallelRequestsIsOneFood()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(RequireLocalTestConnectionString()).Options;
        await using var database = new PostgresDbContext(options);
        var userId = Guid.CreateVersion7();
        var nowUtc = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"package-{userId:N}@example.invalid",
            Username = $"pkg_{userId.ToString("N")[..10]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc,
            IsOnboardingComplete = true
        });
        await database.SaveChangesAsync();

        try
        {
            string[] codes = ["737628064502", "0737628064502"];
            var stored = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(async () =>
            {
                await using var requestDb = new PostgresDbContext(options);
                var store = new PostgresNutritionOverviewStore(requestDb, new PostgresNutritionTargetProjectionStore(requestDb));
                return await store.CreateCustomFoodAsync(userId,
                    new CreateCustomFoodRequest("Synthetic noodles", 100f, "g", 385f, 10f, 71f, 8f, GtinUpc: codes[index % 2]),
                    CancellationToken.None);
            })));

            Xunit.Assert.Single(stored.Select(food => food.FoodItemId).Distinct());
            Xunit.Assert.Equal(1, await database.UserFoodItems.CountAsync(food => food.UserId == userId));
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task GroupedMealsAndCustomFoodsRoundTripAgainstPostgreSql()
    {
        var connectionString = RequireLocalTestConnectionString();
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options;
        await using var database = new PostgresDbContext(options);

        var userId = Guid.CreateVersion7();
        var nowUtc = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(nowUtc);
        await SyntheticTenantSession.SetAsync(database, userId);

        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"nutrition-{userId:N}@example.invalid",
            Username = $"nut_{userId.ToString("N")[..10]}",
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
            Name = "Nutrition Tester",
            Height = 168m,
            Weight = 62m,
            Goal = "Tone",
            WeightGoalPace = "Maintain",
            TrainingExperienceLevel = "Intermediate",
            WorkoutDaysPerWeek = TestWorkoutDaysPerWeek,
            AvailableWorkoutWeekdaysJson = JsonSerializer.Serialize(new[]
                { nameof(DayOfWeek.Monday), nameof(DayOfWeek.Wednesday), nameof(DayOfWeek.Friday) }),
            CycleLength = TestCycleLengthDays,
            ActivitySessionDurationsJson = JsonSerializer.Serialize(new Dictionary<string, int>
            {
                [nameof(WorkoutActivityType.HighVolumeStrength)] = TestStrengthSessionDurationMinutes
            }),
            EquipmentLevel = "FullGym",
            UpdatedAt = nowUtc
        });
        await database.SaveChangesAsync();

        try
        {
            var targetStore = new PostgresNutritionTargetProjectionStore(database);
            var overviewStore = new PostgresNutritionOverviewStore(database, targetStore);

            var customFood = await overviewStore.CreateCustomFoodAsync(
                userId,
                new CreateCustomFoodRequest("Skyr Berry Bowl", 100f, "g", 120f, 15f, 10f, 2f),
                CancellationToken.None);

            Xunit.Assert.NotEqual(0, customFood.FoodItemId);
            Xunit.Assert.Equal("Skyr Berry Bowl", customFood.Name);

            await overviewStore.LogMealAsync(
                userId,
                new LogMealRequest(
                    today,
                    "Breakfast",
                    TimeSpan.FromHours(8),
                    [new MealIngredientInputDto(customFood.FoodItemId, "Skyr Berry Bowl", 200f, 200f, "g", 120f, 15f, 10f, 2f, "Custom")],
                    "Skyr Concept",
                    "Follicular"),
                CancellationToken.None);

            var overview = await overviewStore.GetOverviewAsync(
                userId,
                today,
                "Sweet",
                CancellationToken.None);

            var loggedMeal = Xunit.Assert.Single(overview.Meals, m => m.LoggedMealId > 0);
            Xunit.Assert.Equal("Breakfast", loggedMeal.MealType);
            Xunit.Assert.InRange(loggedMeal.Calories, 239f, 241f);

            var ingredients = await overviewStore.GetMealIngredientsAsync(
                userId,
                loggedMeal.LoggedMealId,
                CancellationToken.None);

            var singleIngredient = Xunit.Assert.Single(ingredients);
            Xunit.Assert.Equal(customFood.FoodItemId, singleIngredient.FoodItemId);
            Xunit.Assert.Equal(200f, singleIngredient.Grams);

            await overviewStore.UpdateMealAsync(
                userId,
                new UpdateMealRequest(
                    loggedMeal.LoggedMealId,
                    today,
                    "Lunch",
                    TimeSpan.FromHours(13),
                    [new MealIngredientInputDto(customFood.FoodItemId, "Skyr Berry Bowl", 150f, 150f, "g", 120f, 15f, 10f, 2f, "Custom")]),
                CancellationToken.None);

            var updatedIngredients = await overviewStore.GetMealIngredientsAsync(
                userId,
                loggedMeal.LoggedMealId,
                CancellationToken.None);
            var updatedSingle = Xunit.Assert.Single(updatedIngredients);
            Xunit.Assert.Equal(150f, updatedSingle.Grams);
        }
        finally
        {
            await database.Users.Where(u => u.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task WorkoutOverviewAndSessionActionsRoundTripAgainstPostgreSql()
    {
        var connectionString = RequireLocalTestConnectionString();
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options;
        await using var database = new PostgresDbContext(options);

        var userId = Guid.CreateVersion7();
        var nowUtc = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(database, userId);
        var today = DateOnly.FromDateTime(nowUtc);

        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"workout-{userId:N}@example.invalid",
            Username = $"wrk_{userId.ToString("N")[..10]}",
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
            Name = "Workout Tester",
            Height = 170m,
            Weight = 64m,
            Goal = "BuildMuscle",
            WeightGoalPace = "Maintain",
            TrainingExperienceLevel = "Intermediate",
            WorkoutDaysPerWeek = TestWorkoutDaysPerWeek,
            AvailableWorkoutWeekdaysJson = JsonSerializer.Serialize(new[]
                { nameof(DayOfWeek.Monday), nameof(DayOfWeek.Wednesday), nameof(DayOfWeek.Friday) }),
            CycleLength = TestCycleLengthDays,
            ActivitySessionDurationsJson = JsonSerializer.Serialize(new Dictionary<string, int>
            {
                [nameof(WorkoutActivityType.HighVolumeStrength)] = TestStrengthSessionDurationMinutes
            }),
            EquipmentLevel = "FullGym",
            PreferredWorkoutActivityTypes = nameof(WorkoutActivityType.HighVolumeStrength),
            UpdatedAt = nowUtc
        });
        await database.SaveChangesAsync();

        try
        {
            var workoutStore = new PostgresWorkoutPlanAndSessionStore(database);
            var archiveStore = new PostgresWorkoutArchiveStore(database);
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

            var emptyOverview = await workoutStore.LoadOverviewAsync(
                userId,
                new WorkoutOverviewRequest(today),
                CancellationToken.None);
            Xunit.Assert.False(await database.WorkoutPlans.AsNoTracking()
                .AnyAsync(plan => plan.UserId == userId));
            Xunit.Assert.DoesNotContain(emptyOverview.Workouts, workout => workout.WorkoutDayId > 0);

            var exerciseId = await database.Exercises.AsNoTracking()
                .OrderBy(exercise => exercise.Id)
                .Select(exercise => exercise.Id)
                .FirstAsync();
            var existingPlanId = Guid.CreateVersion7();
            var existingDayId = Guid.CreateVersion7();
            database.WorkoutPlans.Add(new WorkoutPlanRecord
            {
                Id = existingPlanId,
                UserId = userId,
                Name = "Synthetic existing plan",
                IsActive = true,
                CyclePhaseTarget = "Follicular",
                CreatedAt = nowUtc
            });
            database.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = existingDayId,
                UserId = userId,
                WorkoutPlanId = existingPlanId,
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
                WorkoutDayId = existingDayId,
                ExerciseId = exerciseId,
                Sets = SyntheticStrengthSets,
                Reps = SyntheticStrengthRepetitions,
                // Every real plan row carries its planning slot identity; the occurrence baseline refuses rows without it.
                PlanningSessionIndex = 0,
                PlanningSlotId = "synthetic-slot-1"
            });
            await database.SaveChangesAsync();

            var overview = await workoutStore.LoadOverviewAsync(
                userId, new WorkoutOverviewRequest(today), CancellationToken.None);

            Xunit.Assert.False(string.IsNullOrWhiteSpace(overview.PlanName));
            var activeWorkout = overview.Workouts.First(w => !w.IsRestDay && w.WorkoutDayId > 0);

            var detail = await workoutStore.GetDetailAsync(userId, activeWorkout.WorkoutDayId, CancellationToken.None);
            Xunit.Assert.False(detail.IsRestDay);
            Xunit.Assert.NotEmpty(detail.Exercises);

            var firstExercise = detail.Exercises[0];
            await workoutStore.SaveMovementNoteAsync(
                userId,
                new SaveWorkoutMovementNoteRequest(firstExercise.WorkoutDayExerciseId, "Keep ribcage stacked."),
                CancellationToken.None);

            var note = await workoutStore.GetMovementNoteAsync(
                userId,
                firstExercise.WorkoutDayExerciseId,
                CancellationToken.None);
            Xunit.Assert.Equal("Keep ribcage stacked.", note.Notes);

            var swapCandidates = await workoutStore.GetSwapCandidatesAsync(
                userId,
                firstExercise.WorkoutDayExerciseId,
                CancellationToken.None);
            if (swapCandidates.Count > 0)
            {
                await workoutStore.SwapAsync(
                    userId,
                    new SwapWorkoutExerciseRequest(
                        firstExercise.WorkoutDayExerciseId,
                        swapCandidates[0].ExerciseId,
                        true),
                    CancellationToken.None);
            }

            var beforeStart = await workoutStore.GetDetailAsync(userId, activeWorkout.WorkoutDayId, CancellationToken.None);
            var sessionId = Guid.NewGuid();
            var activeStore = new PostgresWorkoutActiveSessionStore(database, new PostgresIdempotencyExecutor(), TimeProvider.System);
            await activeStore.StartSessionAsync(userId, new StartWorkoutSessionCommand(sessionId.ToString("N"),
                sessionId, "Synthetic workout", nowUtc, PlannedWorkoutDayId: activeWorkout.WorkoutDayId), CancellationToken.None);
            var prescriptionRow = await database.WorkoutDayExercises.SingleAsync(row => row.UserId == userId && row.WorkoutDayId == existingDayId);
            prescriptionRow.IsRemovedByReadiness = true;
            prescriptionRow.Reps += 1;
            await database.SaveChangesAsync();
            var resumed = await workoutStore.GetDetailAsync(userId, activeWorkout.WorkoutDayId, CancellationToken.None);
            Xunit.Assert.Equal(beforeStart.Exercises.Select(item => item.ExerciseId), resumed.Exercises.Select(item => item.ExerciseId));
            Xunit.Assert.Equal(beforeStart.Exercises.Select(item => item.TargetText), resumed.Exercises.Select(item => item.TargetText));
            prescriptionRow = await database.WorkoutDayExercises.SingleAsync(row => row.UserId == userId && row.WorkoutDayId == existingDayId);
            prescriptionRow.IsRemovedByReadiness = false;
            prescriptionRow.Reps -= 1;
            await database.SaveChangesAsync();
            await activeStore.CancelSessionAsync(userId, new CancelWorkoutSessionCommand(sessionId.ToString("N"), sessionId), CancellationToken.None);

            await workoutStore.LogAsync(
                userId,
                new LogWorkoutSessionRequest(
                    activeWorkout.WorkoutDayId,
                    today,
                    detail.Exercises.Select(ex => new WorkoutExerciseLogDto(
                        ex.WorkoutDayExerciseId,
                        ex.ExerciseId,
                        3,
                        10,
                        40f)).ToArray()),
                CancellationToken.None);

            var archiveHistory = await archiveStore.GetWorkoutHistoryAsync(userId, 10, 0, CancellationToken.None);
            Xunit.Assert.NotEmpty(archiveHistory);
            // A legacy unlinked log does not prove that an app session was finished.
            Xunit.Assert.False(await database.WorkoutCompletionDayCredits.AsNoTracking()
                .AnyAsync(credit => credit.UserId == userId && credit.LocalDate == today));
        }
        finally
        {
            await database.Users.Where(u => u.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task UnsafeAnswerStopsActiveWorkoutAndPreservesItsLogsAndCompletedSessions()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(RequireLocalTestConnectionString()).Options;
        await using var database = new PostgresDbContext(options);
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var previousDay = today.AddDays(-1);
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"safety-{userId:N}@example.invalid",
            Username = $"saf_{userId.ToString("N")[..10]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now,
            IsOnboardingComplete = true
        });
        var planId = Guid.NewGuid();
        var unfinishedDayId = Guid.NewGuid();
        var completedDayId = Guid.NewGuid();
        var activeDayId = Guid.NewGuid();
        var logId = Guid.NewGuid();
        var finishedSessionId = Guid.NewGuid();
        var unfinishedSessionId = Guid.NewGuid();
        var activeSessionId = Guid.NewGuid();
        var setId = Guid.NewGuid();
        var previewId = Guid.NewGuid();
        database.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TimeZoneId = TimeZoneInfo.Utc.Id,
            BaselineExperience = TrainingExperienceLevel.Beginner,
            EffectiveExperience = TrainingExperienceLevel.Beginner
        });
        database.WorkoutPlans.Add(new WorkoutPlanRecord
        {
            Id = planId,
            UserId = userId,
            Name = "Synthetic plan",
            IsActive = true,
            CyclePhaseTarget = "Follicular",
            CreatedAt = now
        });
        database.WorkoutPlanProposalsV02.Add(new WorkoutPlanProposalV02Record
        {
            Id = previewId,
            UserId = userId,
            PlanId = planId,
            ExpectedRevisionId = Guid.NewGuid(),
            RulesetVersion = "synthetic-ruleset",
            TrainingPolicyVersion = "synthetic-policy",
            Status = ProposedStatus,
            CreatedAtUtc = now,
            LeaseId = Guid.NewGuid(),
            LeaseFence = InitialLeaseFence,
            ConcurrencyVersion = InitialProposalVersion,
            LeaseExpiresAtUtc = now.Add(PlanningLifecycleRule.FiveMinuteLeaseDuration)
        });
        foreach (var dayId in new[] { unfinishedDayId, completedDayId, activeDayId })
            database.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = dayId,
                UserId = userId,
                WorkoutPlanId = planId,
                DayOfWeek = (int)(dayId == activeDayId ? previousDay.DayOfWeek : today.DayOfWeek),
                WeekIndex = 0,
                Date = dayId == activeDayId ? previousDay : today,
                WorkoutType = "Cardio",
                ActivityTypeId = (int)WorkoutActivityType.Swimming,
                Name = "Synthetic swimming"
            });
        database.WorkoutLogs.Add(new WorkoutLogRecord
        {
            Id = logId,
            UserId = userId,
            WorkoutDayId = unfinishedDayId,
            Date = today,
            CompletionPercent = 100,
            CreatedAt = now
        });
        database.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
        {
            Id = finishedSessionId,
            UserId = userId,
            PlannedWorkoutDayId = completedDayId,
            WorkoutName = "Synthetic finished",
            StartedAt = now,
            CompletedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        });
        database.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
        {
            Id = unfinishedSessionId,
            UserId = userId,
            PlannedWorkoutDayId = unfinishedDayId,
            WorkoutName = "Synthetic abandoned",
            StartedAt = now,
            IsDeleted = true,
            DeletedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        });
        database.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
        {
            Id = activeSessionId,
            UserId = userId,
            PlannedWorkoutDayId = activeDayId,
            WorkoutName = "Synthetic active",
            StartedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        });
        database.ExerciseSetLogs.Add(new ExerciseSetLogRecord
        {
            Id = setId,
            UserId = userId,
            WorkoutSessionLogId = unfinishedSessionId,
            ExerciseName = "Synthetic set",
            SetNumber = 1,
            RepsCompleted = SyntheticStrengthRepetitions,
            CreatedAt = now,
            UpdatedAt = now
        });
        await database.SaveChangesAsync();
        try
        {
            var store = new PostgresStrengthPlanProposalStoreV020(database);
            var unsafeAnswer = new SaveActivityAnswersRequest(0,
                [new(MuscleCuties.UseCases.Features.Workout.Contracts.WorkoutActivityDto.Swimming,
                    HasSwimmingFacilityAccess: false)], null);
            await Xunit.Assert.ThrowsAsync<WorkoutPlanningInputsChangedException>(() => store.SaveAnswersAsync(userId,
                unsafeAnswer with { ExpectedVersion = StaleAnswerVersion }, CancellationToken.None));
            Xunit.Assert.False(await database.WorkoutDays.AsNoTracking().Where(day => day.Id == unfinishedDayId)
                .Select(day => day.IsRemovedBySafety).SingleAsync());
            Xunit.Assert.Equal(ProposedStatus, await database.WorkoutPlanProposalsV02.AsNoTracking()
                .Where(proposal => proposal.Id == previewId).Select(proposal => proposal.Status).SingleAsync());
            Xunit.Assert.Equal(0, (await store.ReadAnswersAsync(userId, CancellationToken.None)).Version);
            var saved = await store.SaveAnswersAsync(userId, unsafeAnswer, CancellationToken.None);
            Xunit.Assert.Equal(ExpiredStatus, await database.WorkoutPlanProposalsV02.AsNoTracking()
                .Where(proposal => proposal.Id == previewId).Select(proposal => proposal.Status).SingleAsync());
            Xunit.Assert.True(await database.WorkoutAccountPlanningStates.AsNoTracking()
                .Where(state => state.UserId == userId).Select(state => state.SafetyRegenerationPending).SingleAsync());
            var retried = await store.SaveAnswersAsync(userId, unsafeAnswer, CancellationToken.None);
            Xunit.Assert.True(saved.SafetyPlanChanged);
            Xunit.Assert.True(retried.SafetyPlanChanged);
            Xunit.Assert.Equal(saved.Version, retried.Version);
            Xunit.Assert.False((await store.ReadAnswersAsync(userId, CancellationToken.None)).SafetyPlanChanged);
            await Xunit.Assert.ThrowsAsync<WorkoutPlanningInputsChangedException>(() => store.SaveAnswersAsync(userId,
                unsafeAnswer with { ActivityEligibilityEvidence = [] }, CancellationToken.None));
            var days = await database.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId)
                .ToDictionaryAsync(day => day.Id);
            Xunit.Assert.True(days[unfinishedDayId].IsRemovedBySafety);
            Xunit.Assert.False(days[completedDayId].IsRemovedBySafety);
            Xunit.Assert.True(days[activeDayId].IsRemovedBySafety);
            Xunit.Assert.True(await database.WorkoutSessionLogs.AsNoTracking()
                .AnyAsync(session => session.Id == activeSessionId && !session.IsDeleted && session.CompletedAt == null));
            Xunit.Assert.True(await database.WorkoutLogs.AsNoTracking().AnyAsync(log => log.Id == logId));
            Xunit.Assert.True(await database.ExerciseSetLogs.AsNoTracking().AnyAsync(set => set.Id == setId));
            var activeStore = new PostgresWorkoutActiveSessionStore(database, new PostgresIdempotencyExecutor(), TimeProvider.System);
            await Xunit.Assert.ThrowsAsync<WorkoutActivityNoLongerSafeException>(() => activeStore.ResumeTimingAsync(userId,
                new ResumeWorkoutTimingCommand("unsafe-resume", activeSessionId), CancellationToken.None));
            await Xunit.Assert.ThrowsAsync<WorkoutActivityNoLongerSafeException>(() => activeStore.UpsertSetAsync(userId,
                new UpsertWorkoutSessionSetCommand("unsafe-set", activeSessionId,
                    new ActiveExerciseSetInput(Guid.NewGuid(), null, "Synthetic set", 1, 0, SyntheticStrengthRepetitions, null, false, 0)),
                CancellationToken.None));
            await Xunit.Assert.ThrowsAsync<WorkoutActivityNoLongerSafeException>(() => activeStore.FinishSessionAsync(userId,
                new FinishWorkoutSessionCommand("unsafe-finish", activeSessionId, now, SyntheticSessionDurationSeconds, null, null),
                CancellationToken.None));

            var safeSwimming = new MuscleCuties.UseCases.Features.Workout.Planning.ActivityEligibilityInputV020(
                MuscleCuties.UseCases.Features.Workout.Contracts.WorkoutActivityDto.Swimming,
                HasSwimmingFacilityAccess: true, CanSwimIndependently: true);
            await store.SaveAnswersAsync(userId, new SaveActivityAnswersRequest(1, [safeSwimming], null), CancellationToken.None);
            // Model a separately applied safe plan before withdrawing the safety evidence.
            await database.WorkoutDays.Where(day => day.Id == unfinishedDayId)
                .ExecuteUpdateAsync(update => update.SetProperty(day => day.IsRemovedBySafety, false));
            await store.SaveAnswersAsync(userId, new SaveActivityAnswersRequest(2,
                [safeSwimming with { CanSwimIndependently = null }], null), CancellationToken.None);
            Xunit.Assert.True(await database.WorkoutDays.AsNoTracking().Where(day => day.Id == unfinishedDayId)
                .Select(day => day.IsRemovedBySafety).SingleAsync());

            await store.SaveAnswersAsync(userId, new SaveActivityAnswersRequest(3, [safeSwimming], null), CancellationToken.None);
            await database.WorkoutDays.Where(day => day.Id == unfinishedDayId)
                .ExecuteUpdateAsync(update => update.SetProperty(day => day.IsRemovedBySafety, false));
            await store.SaveAnswersAsync(userId, new SaveActivityAnswersRequest(4, [], null), CancellationToken.None);
            Xunit.Assert.True(await database.WorkoutDays.AsNoTracking().Where(day => day.Id == unfinishedDayId)
                .Select(day => day.IsRemovedBySafety).SingleAsync());

            var hiitDayId = Guid.NewGuid();
            database.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = hiitDayId,
                UserId = userId,
                WorkoutPlanId = planId,
                DayOfWeek = (int)today.DayOfWeek,
                WeekIndex = 0,
                Date = today,
                WorkoutType = "Cardio",
                ActivityTypeId = (int)WorkoutActivityType.Hiit,
                Name = "Synthetic HIIT"
            });
            await database.SaveChangesAsync();
            var choice = new SaveActivityAnswersRequest(5, [], null)
            { HiitUnderlyingCardioActivity = MuscleCuties.UseCases.Features.Workout.Contracts.WorkoutActivityDto.Cycling };
            await store.SaveAnswersAsync(userId, choice, CancellationToken.None);
            // Changed HIIT history removes no day: starting it reads the current history.
            Xunit.Assert.False(await database.WorkoutDays.AsNoTracking().Where(day => day.Id == hiitDayId)
                .Select(day => day.IsRemovedBySafety).SingleAsync());
            Xunit.Assert.Equal(choice.HiitUnderlyingCardioActivity,
                (await store.ReadAnswersAsync(userId, CancellationToken.None)).HiitUnderlyingCardioActivity);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task CompletingPlannedSessionDoesNotDemoteDurableExperienceWithIncompleteCredits()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(RequireLocalTestConnectionString()).Options;
        await using var database = new PostgresDbContext(options);
        var userId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var dayId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"progress-{userId:N}@example.invalid",
            Username = $"pro_{userId.ToString("N")[..10]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now,
            IsOnboardingComplete = true
        });
        database.UserProfiles.Add(new UserProfileRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = "Synthetic progress",
            Height = 170m,
            Weight = 64m,
            Goal = "BuildMuscle",
            WeightGoalPace = "Maintain",
            TrainingExperienceLevel = nameof(TrainingExperienceLevel.Advanced),
            WorkoutDaysPerWeek = TestWorkoutDaysPerWeek,
            CycleLength = TestCycleLengthDays,
            EquipmentLevel = "FullGym",
            UpdatedAt = now
        });
        database.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TimeZoneId = TimeZoneInfo.Utc.Id,
            BaselineExperience = TrainingExperienceLevel.Beginner,
            EffectiveExperience = TrainingExperienceLevel.Advanced,
            ExperienceVersion = ExistingExperienceVersion,
            PromotionPending = true
        });
        database.WorkoutPlans.Add(new WorkoutPlanRecord
        {
            Id = planId,
            UserId = userId,
            Name = "Synthetic plan",
            IsActive = true,
            CyclePhaseTarget = "Follicular",
            CreatedAt = now
        });
        database.WorkoutDays.Add(new WorkoutDayRecord
        {
            Id = dayId,
            UserId = userId,
            WorkoutPlanId = planId,
            DayOfWeek = (int)today.DayOfWeek,
            WeekIndex = 0,
            Date = today,
            WorkoutType = "Cardio",
            Name = "Synthetic cardio"
        });
        database.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
        {
            Id = sessionId,
            UserId = userId,
            PlannedWorkoutDayId = dayId,
            WorkoutName = "Synthetic cardio",
            StartedAt = now.AddMinutes(-SyntheticElapsedSessionMinutes),
            CreatedAt = now,
            UpdatedAt = now
        });
        await database.SaveChangesAsync();
        try
        {
            var timeProvider = new SyntheticTimeProvider(now);
            var store = new PostgresWorkoutActiveSessionStore(database, new PostgresIdempotencyExecutor(), timeProvider);
            await CompleteSyntheticTimingAsync(store, timeProvider, userId, sessionId);
            var completed = await store.FinishSessionAsync(userId, new FinishWorkoutSessionCommand("synthetic-finish",
                sessionId, now, SyntheticSessionDurationSeconds, RpeRating: 6, Notes: null, DistanceKm: 5.2m),
                CancellationToken.None);
            var persisted = await database.WorkoutSessionLogs.AsNoTracking().SingleAsync(row => row.Id == sessionId);
            Xunit.Assert.Equal(5.2m, completed?.DistanceKm);
            Xunit.Assert.Equal(5.2m, persisted.DistanceKm);
            Xunit.Assert.Equal(6, persisted.RpeRating);
            var state = await database.WorkoutAccountPlanningStates.AsNoTracking().SingleAsync(row => row.UserId == userId);
            Xunit.Assert.Equal(TrainingExperienceLevel.Advanced, state.EffectiveExperience);
            Xunit.Assert.Equal(ExistingExperienceVersion, state.ExperienceVersion);
            Xunit.Assert.True(state.PromotionPending);
            Xunit.Assert.Single(await database.WorkoutCompletionDayCredits.AsNoTracking().Where(row => row.UserId == userId).ToListAsync());
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task FinishingRestDayWithExerciseRowsDoesNotEarnExperienceCredit()
    {
        const int completedPercent = 100;
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(RequireLocalTestConnectionString()).Options;
        await using var database = new PostgresDbContext(options);
        var userId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var dayId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"rest-{userId:N}@example.invalid",
            Username = $"rest_{userId.ToString("N")[..10]}",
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
            BaselineExperience = TrainingExperienceLevel.Beginner,
            EffectiveExperience = TrainingExperienceLevel.Beginner
        });
        database.WorkoutPlans.Add(new WorkoutPlanRecord
        {
            Id = planId,
            UserId = userId,
            Name = "Synthetic plan",
            IsActive = true,
            CyclePhaseTarget = "Follicular",
            CreatedAt = now
        });
        database.WorkoutDays.Add(new WorkoutDayRecord
        {
            Id = dayId,
            UserId = userId,
            WorkoutPlanId = planId,
            DayOfWeek = (int)today.DayOfWeek,
            WeekIndex = 0,
            Date = today,
            WorkoutType = "Rest",
            Name = "Synthetic rest"
        });
        var exerciseId = await database.Exercises.AsNoTracking().OrderBy(exercise => exercise.Id)
            .Select(exercise => exercise.Id).FirstAsync();
        database.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            WorkoutDayId = dayId,
            ExerciseId = exerciseId,
            Sets = SyntheticStrengthSets,
            Reps = SyntheticStrengthRepetitions
        });
        database.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
        {
            Id = sessionId,
            UserId = userId,
            PlannedWorkoutDayId = dayId,
            WorkoutName = "Synthetic rest",
            StartedAt = now.AddMinutes(-SyntheticElapsedSessionMinutes),
            CreatedAt = now,
            UpdatedAt = now
        });
        database.WorkoutLogs.Add(new WorkoutLogRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            WorkoutDayId = dayId,
            PlannedSessionId = sessionId,
            Date = today,
            CompletionPercent = completedPercent,
            CreatedAt = now
        });
        await database.SaveChangesAsync();
        try
        {
            var timeProvider = new SyntheticTimeProvider(now);
            var store = new PostgresWorkoutActiveSessionStore(database, new PostgresIdempotencyExecutor(), timeProvider);
            await CompleteSyntheticTimingAsync(store, timeProvider, userId, sessionId);
            var result = await store.FinishSessionAsync(userId, new FinishWorkoutSessionCommand("synthetic-rest-finish", sessionId, now,
                SyntheticSessionDurationSeconds, null, null), CancellationToken.None);
            Xunit.Assert.NotNull(result);
            Xunit.Assert.NotNull(result.CompletedAtUtc);
            Xunit.Assert.False(await database.WorkoutCompletionDayCredits.AsNoTracking().AnyAsync(row => row.UserId == userId));
            var state = await database.WorkoutAccountPlanningStates.AsNoTracking().SingleAsync(row => row.UserId == userId);
            Xunit.Assert.Equal(TrainingExperienceLevel.Beginner, state.EffectiveExperience);
            Xunit.Assert.False(state.PromotionPending);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    private static async Task CompleteSyntheticTimingAsync(PostgresWorkoutActiveSessionStore store,
        SyntheticTimeProvider clock, Guid userId, Guid sessionId)
    {
        var running = await store.ResumeTimingAsync(userId, new ResumeWorkoutTimingCommand("synthetic-resume", sessionId), CancellationToken.None);
        Xunit.Assert.NotNull(running?.TimingIntervalId);
        clock.Advance(TimeSpan.FromSeconds(SyntheticSessionDurationSeconds));
        await store.CheckpointTimingAsync(userId, new CheckpointWorkoutTimingCommand("synthetic-complete", sessionId,
            running!.TimingIntervalId!.Value, SyntheticSessionDurationSeconds, true), CancellationToken.None);
    }

    private sealed class SyntheticTimeProvider(DateTime utc) : TimeProvider
    {
        private DateTimeOffset _now = new(utc, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan elapsed) => _now += elapsed;
    }

    private static string RequireLocalTestConnectionString() =>
        TestPostgresConnection.Require(SyntheticDatabasePrefix);
}
