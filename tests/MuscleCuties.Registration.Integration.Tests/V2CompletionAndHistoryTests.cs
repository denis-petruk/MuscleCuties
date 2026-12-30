using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Dashboard;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Targets;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Archive;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class V2CompletionAndHistoryTests
{
    [PostgresFact]
    public async Task S18_partial_observed_sets_resume_from_a_fresh_database_context()
    {
        await using var fixture = await Fixture.CreateAsync();
        var row = new ActiveExerciseSetInput(Guid.NewGuid(), fixture.ExerciseId.ToString(CultureInfo.InvariantCulture),
            "Synthetic observed movement", 1, 25m, 9, null, false, 90);
        await fixture.Sessions.UpsertSetAsync(fixture.UserId,
            new UpsertWorkoutSessionSetCommand("save-partial", fixture.SessionId, row), CancellationToken.None);
        await using var fresh = new PostgresDbContext(fixture.Options);
        await SyntheticTenantSession.SetAsync(fresh, fixture.UserId);
        var sessions = new PostgresWorkoutActiveSessionStore(fresh, new PostgresIdempotencyExecutor(), TimeProvider.System);
        var resumed = await sessions.GetSessionAsync(fixture.UserId, fixture.SessionId, CancellationToken.None);
        Assert.NotNull(resumed);
        Assert.False(resumed.IsCompleted);
        var restored = Assert.Single(resumed.Sets);
        Assert.Equal(row.SetId, restored.SetId);
        Assert.Equal(9, restored.RepsCompleted);
        Assert.Equal(25m, restored.WeightKg);
        Assert.Null(restored.Rpe);
        Assert.Empty(await fresh.WorkoutCompletionDayCredits.Where(item => item.UserId == fixture.UserId).ToListAsync());
    }

    [PostgresTheory]
    [InlineData(WorkoutType.Strength, WorkoutActivityType.GeneralStrength, 2830, "28 min")]
    [InlineData(WorkoutType.Strength, WorkoutActivityType.HighVolumeStrength, 2850, "29 min")]
    [InlineData(WorkoutType.Strength, WorkoutActivityType.StrengthHighIntensity, 0, "Flexible")]
    [InlineData(WorkoutType.Strength, WorkoutActivityType.GeneralStrength, null, "Flexible")]
    [InlineData(WorkoutType.Strength, null, 2830, "28 min")]
    [InlineData(WorkoutType.Strength, WorkoutActivityType.RockClimbing, 2830, "45-60 min")]
    [InlineData(WorkoutType.Cardio, WorkoutActivityType.Walking, 2830, "45-60 min")]
    public async Task Today_shows_the_stored_estimate_only_for_scheduled_strength(
        WorkoutType type, WorkoutActivityType? activity, int? hundredths, string expected)
    {
        await using var fixture = await Fixture.CreateAsync();
        var day = await fixture.PendingDayAsync();
        day.WorkoutType = type.ToString();
        day.ActivityTypeId = (int?)activity;
        day.PlannedMainDurationMinutes = hundredths / 100m;
        await fixture.Db.SaveChangesAsync();

        var today = await fixture.LoadTodayAsync();
        Assert.Equal(fixture.StableDayId, today.WorkoutDayId);
        Assert.Equal("Scheduled for today", today.SessionProgressText);
        Assert.Equal(expected, today.WorkoutDurationText);
    }

    [PostgresTheory]
    [InlineData(-7, 0, false)]
    [InlineData(7, 1, false)]
    [InlineData(null, 1, false)]
    [InlineData(null, 0, true)]
    [InlineData(0, 2, true)]
    public async Task Today_matches_the_local_date_or_the_current_undated_week(int? offset, int week, bool scheduled)
    {
        await using var fixture = await Fixture.CreateAsync();
        var day = await fixture.PendingDayAsync();
        day.Date = offset is int days ? fixture.Today.AddDays(days) : null;
        day.WeekIndex = week;
        await fixture.Db.SaveChangesAsync();

        var today = await fixture.LoadTodayAsync();
        Assert.Equal(scheduled ? fixture.StableDayId : 0, today.WorkoutDayId);
        Assert.Equal(scheduled ? "Scheduled for today" : "Rest day", today.SessionProgressText);
    }

    [PostgresTheory]
    [InlineData(WorkoutType.Strength, true, false, false)]
    [InlineData(WorkoutType.Strength, false, true, false)]
    [InlineData(WorkoutType.Strength, false, false, true)]
    [InlineData(WorkoutType.Rest, false, false, false)]
    public async Task Today_does_not_replace_a_removed_or_rest_date_with_a_legacy_day(
        WorkoutType type, bool safety, bool readiness, bool userAdjustment)
    {
        await using var fixture = await Fixture.CreateAsync();
        var day = await fixture.PendingDayAsync();
        day.IsRemovedBySafety = safety;
        day.IsRemovedByReadiness = readiness;
        day.IsRemovedByUserAdjustment = userAdjustment;
        day.WorkoutType = type.ToString();
        fixture.Db.WorkoutDays.Add(new WorkoutDayRecord
        {
            Id = Guid.NewGuid(), UserId = fixture.UserId, WorkoutPlanId = day.WorkoutPlanId,
            DayOfWeek = day.DayOfWeek, Name = "Undated", WorkoutType = nameof(WorkoutType.Strength)
        });
        await fixture.Db.SaveChangesAsync();

        var today = await fixture.LoadTodayAsync();
        Assert.Equal(0, today.WorkoutDayId);
        Assert.Equal("Rest day", today.SessionProgressText);
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Today_prefers_strength_only_when_eligible_on_a_shared_date(bool removed)
    {
        await using var fixture = await Fixture.CreateAsync();
        var day = await fixture.PendingDayAsync();
        day.IsRemovedBySafety = removed;
        day.PlannedMainDurationMinutes = 28m;
        var walk = new WorkoutDayRecord
        {
            Id = Guid.NewGuid(), UserId = fixture.UserId, WorkoutPlanId = day.WorkoutPlanId,
            DayOfWeek = day.DayOfWeek, Date = day.Date, Name = "Walk", WorkoutType = nameof(WorkoutType.Cardio),
            ActivityTypeId = (int)WorkoutActivityType.Walking
        };
        fixture.Db.WorkoutDays.Add(walk);
        await fixture.Db.SaveChangesAsync();

        var today = await fixture.LoadTodayAsync();
        Assert.Equal(removed ? PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(walk.Id) : fixture.StableDayId,
            today.WorkoutDayId);
        Assert.Equal(removed ? walk.Name : day.Name, today.WorkoutTitle);
        Assert.Equal(removed ? "45-60 min" : "28 min", today.WorkoutDurationText);
        Assert.Equal(removed ? 0 : 1, Assert.Single(today.WorkoutActivitySections).ExerciseCount);
    }

    [PostgresTheory]
    [InlineData(false, 216, "3 min")]
    [InlineData(true, 0, "Not recorded")]
    [InlineData(true, 1, "<1 min")]
    [InlineData(true, 30, "<1 min")]
    [InlineData(true, 31, "1 min")]
    [InlineData(true, 60, "1 min")]
    [InlineData(true, 89, "1 min")]
    [InlineData(true, 90, "2 min")]
    [InlineData(true, 150, "2 min")]
    [InlineData(true, 151, "3 min")]
    [InlineData(true, 216, "4 min")]
    public async Task Today_uses_archive_minutes_only_after_completion(bool finished, int seconds, string expected)
    {
        await using var fixture = await Fixture.CreateAsync();
        var session = await fixture.Db.WorkoutSessionLogs.SingleAsync(row => row.Id == fixture.SessionId);
        // The wall clock and confirmed progress deliberately differ from the archived duration.
        session.StartedAt = fixture.Today.ToDateTime(new TimeOnly(8, 0), DateTimeKind.Utc);
        session.CompletedAt = finished ? session.StartedAt.AddMinutes(8) : null;
        session.TotalDurationSeconds = seconds;
        await fixture.Db.SaveChangesAsync();

        var today = await fixture.LoadTodayAsync();
        Assert.Equal(fixture.StableDayId, today.WorkoutDayId);
        Assert.Equal(finished ? "Completed Today" : "In Progress", today.WorkoutSubtitle);
        Assert.Equal(expected, today.WorkoutDurationText);

        var archive = new PostgresWorkoutArchiveStore(fixture.Db);
        var history = await archive.GetWorkoutHistoryAsync(fixture.UserId, 1, 0);
        if (!finished)
        {
            Assert.Empty(history);
            return;
        }

        var row = Assert.Single(history);
        Assert.Equal(fixture.SessionId, row.Id);
        Assert.Equal(seconds, row.TotalDurationSeconds);
        var detail = await archive.GetWorkoutSessionDetailAsync(fixture.UserId, row.Id);
        Assert.NotNull(detail);
        Assert.Equal(seconds, detail.TotalDurationSeconds);
    }

    [PostgresFact]
    public async Task S18_Today_resume_uses_the_actual_planned_day_identifier()
    {
        await using var fixture = await Fixture.CreateAsync();
        var today = await fixture.LoadTodayAsync();
        Assert.Equal("In Progress", today.WorkoutSubtitle);
        Assert.Equal("1 min", today.WorkoutDurationText);
        Assert.Equal(fixture.StableDayId, today.WorkoutDayId);
        Assert.NotNull(await fixture.Sessions.GetPlannedSessionAsync(fixture.UserId, today.WorkoutDayId, CancellationToken.None));
    }

    [PostgresFact]
    public async Task S19_duplicate_completion_has_one_log_one_day_credit_and_matching_Today_Train_terminal_state()
    {
        await using var fixture = await Fixture.CreateAsync();
        var workout = new PostgresWorkoutPlanAndSessionStore(fixture.Db);
        var log = new LogWorkoutSessionRequest(fixture.StableDayId, fixture.Today,
            [new WorkoutExerciseLogDto(PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(fixture.ExerciseRowId),
                fixture.ExerciseId, 2, 10, 25f, ObservedSets: [new(1, 10, 25m), new(2, 10, 25m)])],
            fixture.SessionId);
        await workout.LogAsync(fixture.UserId, log, CancellationToken.None);
        await workout.LogAsync(fixture.UserId, log, CancellationToken.None);
        var finish = new FinishWorkoutSessionCommand("finish", fixture.SessionId, fixture.Now, 60, null, null);
        var completed = await fixture.Sessions.FinishSessionAsync(fixture.UserId, finish, CancellationToken.None);
        var replay = await fixture.Sessions.FinishSessionAsync(fixture.UserId, finish, CancellationToken.None);
        var anotherKey = await fixture.Sessions.FinishSessionAsync(fixture.UserId,
            finish with { IdempotencyKey = "finish-again" }, CancellationToken.None);
        Assert.NotNull(completed);
        Assert.True(completed.IsCompleted);
        Assert.Equal(JsonSerializer.Serialize(completed with { Replayed = false }),
            JsonSerializer.Serialize(replay! with { Replayed = false }));
        Assert.Equal(completed.CompletedAtUtc, anotherKey!.CompletedAtUtc);
        Assert.True(anotherKey.IsCompleted);
        Assert.True(completed.FinishReceipt);
        Assert.True(replay!.FinishReceipt);
        Assert.False(anotherKey.FinishReceipt); // Another key sees history, not a receipt for its request.
        Assert.Single(await fixture.Db.WorkoutLogs.AsNoTracking().Where(item => item.UserId == fixture.UserId).ToListAsync());
        var credit = Assert.Single(await fixture.Db.WorkoutCompletionDayCredits.AsNoTracking()
            .Where(item => item.UserId == fixture.UserId).ToListAsync());
        Assert.Equal(fixture.Today, credit.LocalDate);
        var train = await workout.LoadOverviewAsync(fixture.UserId, new WorkoutOverviewRequest(fixture.Today));
        Assert.True(Assert.Single(train.Workouts, item => item.WorkoutDayId == fixture.StableDayId).IsCompleted);
        var today = await fixture.LoadTodayAsync();
        Assert.Equal("Completed Today", today.WorkoutSubtitle);
        Assert.Equal("1 min", today.WorkoutDurationText);
        Assert.Equal(fixture.StableDayId, today.WorkoutDayId);
        Assert.StartsWith("Completed (", today.SessionProgressText, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Logging_one_exercise_keeps_the_sets_of_another_one_with_the_same_number()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        var identity = await ExerciseIdentityLoader.LoadAsync(db, CancellationToken.None);
        var names = await db.Exercises.AsNoTracking().ToDictionaryAsync(row => row.Id, row => row.Name);
        // A definition whose number is the public id of a different exercise.
        var definition = (await db.WorkoutExerciseDefinitions.AsNoTracking().OrderBy(row => row.Id).ToListAsync())
            .First(row => identity.PublicIdForDefinition(row.Id) is { } known && known != row.Id &&
                names.ContainsKey(row.Id) && identity.DefinitionIdForPublic(row.Id) is not null);
        var publicId = identity.PublicIdForDefinition(definition.Id)!.Value;
        await db.WorkoutDayExercises.Where(row => row.Id == fixture.ExerciseRowId).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.ExerciseId, definition.Id).SetProperty(row => row.PlanningSlotId, "v2-synthetic"));
        db.ChangeTracker.Clear();
        var session = await db.WorkoutSessionLogs.SingleAsync(row => row.Id == fixture.SessionId);
        session.PlannedPrescriptionSnapshotJson = new PlannedPrescriptionSnapshot(fixture.DayId, "Synthetic V2 session",
            "Strength", (int)WorkoutActivityType.GeneralStrength, null,
            [new PlannedExerciseSnapshot(fixture.ExerciseRowId, definition.Id, 2, 0, 10, null, false)
                { PlanningSlotId = "v2-synthetic" }]).Serialize();
        await db.SaveChangesAsync();
        var other = new ActiveExerciseSetInput(Guid.NewGuid(), definition.Id.ToString(CultureInfo.InvariantCulture),
            names[definition.Id], 1, 40m, 5, null, false, 90);
        var same = new ActiveExerciseSetInput(Guid.NewGuid(), publicId.ToString(CultureInfo.InvariantCulture),
            names[publicId], 1, 20m, 5, null, false, 90);
        foreach (var set in new[] { other, same })
            await fixture.Sessions.UpsertSetAsync(fixture.UserId,
                new UpsertWorkoutSessionSetCommand($"live-{set.SetId}", fixture.SessionId, set), CancellationToken.None);

        await new PostgresWorkoutPlanAndSessionStore(db).LogAsync(fixture.UserId, new LogWorkoutSessionRequest(
            fixture.StableDayId, fixture.Today,
            [new WorkoutExerciseLogDto(PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(fixture.ExerciseRowId),
                publicId, 2, 10, 25f, ObservedSets: [new(1, 10, 25m), new(2, 10, 25m)])], fixture.SessionId));

        var sets = await db.ExerciseSetLogs.AsNoTracking()
            .Where(row => row.WorkoutSessionLogId == fixture.SessionId && !row.IsDeleted).ToListAsync();
        Assert.Contains(sets, row => row.Id == other.SetId);
        Assert.DoesNotContain(sets, row => row.Id == same.SetId);
        Assert.Equal(3, sets.Count);
        Assert.Equal(40m * 5 + 25m * 20, (await db.WorkoutSessionLogs.AsNoTracking()
            .SingleAsync(row => row.Id == fixture.SessionId)).TotalVolumeKg);
    }

    [PostgresFact]
    public async Task Archive_edits_require_completion_and_preserve_the_total_from_concurrent_set_edits()
    {
        await using var fixture = await Fixture.CreateAsync();
        var archive = new PostgresWorkoutArchiveStore(fixture.Db);
        var workout = new PostgresWorkoutPlanAndSessionStore(fixture.Db);
        var log = new LogWorkoutSessionRequest(fixture.StableDayId, fixture.Today,
            [new WorkoutExerciseLogDto(PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(fixture.ExerciseRowId),
                fixture.ExerciseId, 2, 10, 25f, ObservedSets: [new(1, 10, 25m), new(2, 10, 25m)])],
            fixture.SessionId);
        await workout.LogAsync(fixture.UserId, log);
        var setIds = await fixture.Db.ExerciseSetLogs.AsNoTracking()
            .Where(set => set.WorkoutSessionLogId == fixture.SessionId)
            .OrderBy(set => set.SetNumber).Select(set => set.Id).ToListAsync();
        Assert.Equal(2, setIds.Count);
        Assert.Null(await archive.GetWorkoutSessionDetailAsync(fixture.UserId, fixture.SessionId));
        Assert.False(await archive.UpdateWorkoutSessionNotesAsync(fixture.UserId, fixture.SessionId, "Active workout", 5));
        Assert.False(await archive.UpdateExerciseSetAsync(fixture.UserId, setIds[0], 30, 8));

        var completed = await fixture.Sessions.FinishSessionAsync(fixture.UserId,
            new FinishWorkoutSessionCommand("finish-for-archive", fixture.SessionId, fixture.Now, 60, null, null),
            CancellationToken.None);
        Assert.True(completed?.IsCompleted);

        await using var secondContext = new PostgresDbContext(fixture.Options);
        var secondArchive = new PostgresWorkoutArchiveStore(secondContext);
        var edits = await Task.WhenAll(
            archive.UpdateExerciseSetAsync(fixture.UserId, setIds[0], 30, 8),
            secondArchive.UpdateExerciseSetAsync(fixture.UserId, setIds[1], 35, 9));
        Assert.All(edits, updated => Assert.True(updated));
        var archived = await fixture.Db.WorkoutSessionLogs.AsNoTracking().SingleAsync(row => row.Id == fixture.SessionId);
        Assert.Equal(30m * 8 + 35m * 9, archived.TotalVolumeKg);
        Assert.NotNull(await archive.GetWorkoutSessionDetailAsync(fixture.UserId, fixture.SessionId));
    }

    [PostgresFact]
    public async Task Cardio_history_samples_the_latest_supported_results_in_chronological_order()
    {
        await using var fixture = await Fixture.CreateAsync();
        var plannedDay = await fixture.Db.WorkoutDays.SingleAsync(day => day.Id == fixture.DayId);
        plannedDay.ActivityTypeId = (int)WorkoutActivityType.Walking;
        fixture.Db.WorkoutSessionLogs.AddRange(Enumerable.Range(1, 201).Select(daysAgo =>
            new WorkoutSessionLogRecord
            {
                Id = Guid.NewGuid(),
                UserId = fixture.UserId,
                WorkoutName = "Synthetic walking",
                StartedAt = fixture.Now.AddDays(-daysAgo).AddMinutes(-30),
                CompletedAt = fixture.Now.AddDays(-daysAgo),
                TotalDurationSeconds = 1800,
                PlannedWorkoutDayId = daysAgo == 1 ? fixture.DayId : null,
                UnplannedActivityType = daysAgo == 1 ? null : (int)WorkoutActivityType.Walking,
                CreatedAt = fixture.Now,
                UpdatedAt = fixture.Now
            }));
        fixture.Db.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
        {
            Id = Guid.NewGuid(),
            UserId = fixture.UserId,
            WorkoutName = "Synthetic unclassified session",
            StartedAt = fixture.Now.AddMinutes(-30),
            CompletedAt = fixture.Now.AddMinutes(-1),
            TotalDurationSeconds = 1800,
            CreatedAt = fixture.Now,
            UpdatedAt = fixture.Now
        });
        await fixture.Db.SaveChangesAsync();

        var cardio = await V2ObservedHistory.LoadCardioAsync(fixture.Db, fixture.UserId, "UTC", CancellationToken.None);
        Assert.Equal(200, cardio.Count);
        Assert.All(cardio, item => Assert.Equal(WorkoutActivityType.Walking, item.Activity));
        Assert.Equal(fixture.Today.AddDays(-200), cardio[0].LocalDate);
        Assert.Equal(fixture.Today.AddDays(-1), cardio[^1].LocalDate);
    }

    [PostgresFact]
    public async Task Completed_activity_credit_uses_actual_bout_and_owner_not_planned_date_or_distance()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var other = await Fixture.CreateAsync();
        static WorkoutSessionLogRecord Walk(Fixture f, int seconds, bool done) => new()
        {
            Id = Guid.NewGuid(), UserId = f.UserId, WorkoutName = "Synthetic walking",
            StartedAt = f.Now.AddMinutes(-50), CompletedAt = done ? f.Now : null,
            UnplannedActivityType = (int)WorkoutActivityType.Walking, TotalDurationSeconds = seconds,
            DistanceKm = 2, CreatedAt = f.Now, UpdatedAt = f.Now
        };
        var a = Walk(fixture, 310, true);
        a.PlannedLocalDate = fixture.Today.AddDays(-30);
        var b = Walk(fixture, 410, true);
        fixture.Db.WorkoutSessionLogs.AddRange(a,b,Walk(fixture,0,true),Walk(fixture,1200,false));
        other.Db.WorkoutSessionLogs.Add(Walk(other,3600,true));
        await fixture.Db.SaveChangesAsync();
        await other.Db.SaveChangesAsync();
        var rows = await V2ObservedHistory.LoadCardioAsync(fixture.Db,fixture.UserId,"UTC",CancellationToken.None);
        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows.Select(x=>x.CompletedSessionId).Distinct().Count());
        Assert.All(rows, x=>Assert.Equal(fixture.Today, x.LocalDate));
        Assert.Equal(12L, MuscleCuties.Core.Domain.Workout.Planning.V2.WorkoutProgressionAndRecoveryV2
            .CompletedMinutesThisWeek(WorkoutActivityType.Walking, fixture.Today, fixture.Today, rows));
    }

    [PostgresFact]
    public async Task Durable_completed_days_promote_and_detect_a_29_day_break_without_creating_credits()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Db.WorkoutCompletionDayCredits.AddRange(Enumerable.Range(0, 20).Select(index =>
            new WorkoutCompletionDayCreditRecord
            {
                Id = Guid.NewGuid(),
                UserId = fixture.UserId,
                LocalDate = fixture.Today.AddDays(-29 - index),
                AcceptedAtUtc = fixture.Now.AddDays(-29 - index),
                TimeZoneId = "UTC"
            }));
        await fixture.Db.SaveChangesAsync();
        var source = await new PostgresStrengthPlanPreviewSourceV020(fixture.Db).LoadAsync(fixture.UserId, CancellationToken.None);
        Assert.NotNull(source);
        Assert.Equal(20, source.DistinctCompletedWorkoutDays);
        Assert.True(source.IsReturningAfterDetraining);
        Assert.Empty(source.PriorObservedSets);
        Assert.Equal(20, await fixture.Db.WorkoutCompletionDayCredits.CountAsync(item => item.UserId == fixture.UserId));
    }

    [PostgresTheory]
    [InlineData(28, false)]
    [InlineData(29, true)]
    public async Task Established_observed_history_detects_detraining_without_inventing_day_credits(int gapDays, bool expectedReturning)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Db.UserProfiles.Where(row => row.UserId == fixture.UserId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.TrainingExperienceLevel, "Advanced"));
        await fixture.Db.WorkoutAccountPlanningStates.Where(row => row.UserId == fixture.UserId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.EffectiveExperience, TrainingExperienceLevel.Advanced));
        var completedAt = fixture.Now.AddDays(-gapDays);
        await fixture.Db.WorkoutSessionLogs.Where(row => row.Id == fixture.SessionId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.CompletedAt, completedAt)
                .SetProperty(row => row.StartedAt, completedAt.AddMinutes(-30)));
        // The fixture session is a legacy-shaped snapshot, so its set logs carry the public catalog id and name of the
        // same exercise. A definition id there would be read as a different exercise.
        var linkedDefinition = await fixture.Db.WorkoutExerciseDefinitions.AsNoTracking()
            .SingleAsync(row => row.Id == fixture.ExerciseId);
        var linkedPublic = await fixture.Db.Exercises.AsNoTracking()
            .SingleAsync(row => row.Code == $"ENGINE_{linkedDefinition.SourceExerciseId}");
        fixture.Db.ExerciseSetLogs.Add(new ExerciseSetLogRecord
        {
            Id = Guid.NewGuid(),
            UserId = fixture.UserId,
            WorkoutSessionLogId = fixture.SessionId,
            ExerciseId = linkedPublic.Id.ToString(CultureInfo.InvariantCulture),
            ExerciseName = linkedPublic.Name,
            IsObserved = true,
            SetNumber = 1,
            RepsCompleted = 10,
            WeightKg = 25m,
            CreatedAt = completedAt,
            UpdatedAt = completedAt
        });
        await fixture.Db.SaveChangesAsync();
        var source = await new PostgresStrengthPlanPreviewSourceV020(fixture.Db).LoadAsync(fixture.UserId, CancellationToken.None);
        Assert.NotNull(source);
        Assert.Equal(expectedReturning, source.IsReturningAfterDetraining);
        Assert.Equal(0, source.DistinctCompletedWorkoutDays);
        Assert.Single(source.PriorObservedSets);
        Assert.Empty(await fixture.Db.WorkoutCompletionDayCredits.Where(row => row.UserId == fixture.UserId).ToListAsync());
    }

    [PostgresFact]
    public async Task S04_real_durable_ledger_promotes_beginner_to_advanced_and_generates_five_days_from_reviewed_catalog()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Db.WorkoutCompletionDayCredits.AddRange(Enumerable.Range(0, 130).Select(index =>
            new WorkoutCompletionDayCreditRecord
            {
                Id = Guid.NewGuid(),
                UserId = fixture.UserId,
                LocalDate = fixture.Today.AddDays(-index),
                AcceptedAtUtc = fixture.Now.AddDays(-index),
                TimeZoneId = "UTC"
            }));
        await fixture.Db.SaveChangesAsync();
        var source = await new PostgresStrengthPlanPreviewSourceV020(fixture.Db).LoadAsync(fixture.UserId, CancellationToken.None);
        Assert.NotNull(source);
        var request = new StrengthPlanPreviewRequestV020(WorkoutActivityDto.GeneralStrength, fixture.Today, null)
        {
            AvailableWeekdays = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
            ActivitySessionDurationsMinutes = new Dictionary<int, int> { [(int)WorkoutActivityType.GeneralStrength] = 90 }
        };
        var result = WorkoutGenerationV2Service.GenerateFromPreviewSource(request, source);
        Assert.Equal(130, source.DistinctCompletedWorkoutDays);
        Assert.False(source.IsReturningAfterDetraining);
        Assert.Contains(result.RuleTrace, trace => trace.StartsWith("Experience:Advanced;", StringComparison.Ordinal));
        Assert.Equal(5, result.AdaptedSessions.Count);
        Assert.All(result.AdaptedSessions, session => Assert.NotEmpty(session.Exercises));
        // The start weekday must not cost a session: every start in the coming week keeps all five weekdays.
        foreach (var start in Enumerable.Range(0, 7).Select(fixture.Today.AddDays))
        {
            var week = WorkoutGenerationV2Service.GenerateFromPreviewSource(request with { LocalDate = start },
                source with { CurrentAccountLocalDate = start });
            Assert.Equal(request.AvailableWeekdays.Order(), week.AdaptedSessions.Select(session => session.Weekday).Order());
            Assert.All(week.AdaptedSessions, session => Assert.NotEmpty(session.Exercises));
        }
    }

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task V2_session_preserves_prescription_order_and_does_not_classify_crunch_as_running(bool verifyOrder)
    {
        await using var fixture = await Fixture.CreateAsync();
        var crunch = await fixture.Db.Exercises.AsNoTracking().FirstAsync(exercise => exercise.Name == "Cable Crunch");
        var hip = await fixture.Db.Exercises.AsNoTracking().SingleAsync(exercise => exercise.Id == fixture.ExerciseId);
        var crunchRow = Guid.NewGuid();
        fixture.Db.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
        {
            Id = crunchRow,
            UserId = fixture.UserId,
            WorkoutDayId = fixture.DayId,
            ExerciseId = crunch.Id,
            Sets = 2,
            Reps = 10
        });
        var generation = new GenerationSessionV2(0, fixture.Today.DayOfWeek, fixture.Today,
            (int)WorkoutActivityType.GeneralStrength, 6, 30m,
            [new GenerationExerciseV2(0, hip.Id, hip.Name, 1, 2, 8, 12, 3, 120, "CalibrationRequired", null, null, false, "InitialLoadCalibrationRequired"),
             new GenerationExerciseV2(1, crunch.Id, crunch.Name, 0, 2, 10, 15, 3, 90, "CalibrationRequired", null, null, false, "InitialLoadCalibrationRequired")]);
        // The legacy row order differs from the accepted V2 order, as happens after unordered DB reads.
        var snapshot = new PlannedPrescriptionSnapshot(fixture.DayId, "Synthetic V2 session", "Strength",
            (int)WorkoutActivityType.GeneralStrength, null,
            [new PlannedExerciseSnapshot(crunchRow, crunch.Id, 2, 0, 10, null, false),
             new PlannedExerciseSnapshot(fixture.ExerciseRowId, hip.Id, 2, 0, 8, null, false)])
        { GenerationV2 = generation };
        await fixture.Db.SaveChangesAsync();
        await fixture.Db.WorkoutSessionLogs.Where(row => row.Id == fixture.SessionId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.PlannedPrescriptionSnapshotJson, snapshot.Serialize()));
        var detail = await new PostgresWorkoutPlanAndSessionStore(fixture.Db).GetDetailAsync(fixture.UserId, fixture.StableDayId);
        if (verifyOrder)
        {
            Assert.Equal(new[] { hip.Id, crunch.Id }, detail.Exercises.Select(exercise => exercise.ExerciseId));
            Assert.Contains(detail.Exercises[0].Sets, set => set.IsWarmup);
        }
        else
        {
            Assert.Equal("STRENGTH", Assert.Single(detail.Activities).Tag);
            var movement = Assert.Single(detail.Exercises, exercise => exercise.ExerciseId == crunch.Id);
            Assert.False(movement.UsesEnduranceMetrics);
            Assert.True(movement.UsesWeight);
            Assert.Equal(2, movement.Sets.Count);
        }
    }

    [PostgresFact]
    public async Task Weekly_demand_reads_only_its_owners_frozen_occurrence_not_live_day_or_other_owner()
    {
        await using var first = await Fixture.CreateAsync();
        await using var second = await Fixture.CreateAsync();
        Assert.Equal(first.ExerciseId, second.ExerciseId);
        static async Task Complete(Fixture f, int required, int actual)
        {
            const string slot = "v2-squat-0";
            var name = await f.Db.WorkoutExerciseDefinitions.Where(x=>x.Id == f.ExerciseId)
                .Select(x=>x.Name).SingleAsync();
            var snapshot = new PlannedPrescriptionSnapshot(f.DayId, "Synthetic", "Strength",
                (int)WorkoutActivityType.GeneralStrength, null,
                [new PlannedExerciseSnapshot(f.ExerciseRowId, f.ExerciseId, required + 1, 1, 8, null, false) { PlanningSlotId = slot }])
            {
                GenerationV2 = new(0, f.Today.DayOfWeek, f.Today, (int)WorkoutActivityType.GeneralStrength, 6, 30,
                    [new GenerationExerciseV2(0, f.ExerciseId, name, 0, 6, 8, 10, 3, 90,
                        "CalibrationRequired", null, null, false, "Synthetic") {SlotId = slot}])
            };
            string frozen = snapshot.Serialize();
            await f.Db.WorkoutSessionLogs.Where(x=>x.Id == f.SessionId).ExecuteUpdateAsync(set =>
                set.SetProperty(x=>x.CompletedAt, f.Now).SetProperty(x=>x.PlannedPrescriptionSnapshotJson, frozen));
            f.Db.ExerciseSetLogs.AddRange(Enumerable.Range(1,actual).Select(n=>new ExerciseSetLogRecord
            {
                Id = Guid.NewGuid(), UserId = f.UserId, WorkoutSessionLogId = f.SessionId,
                ExerciseId = f.ExerciseId.ToString(CultureInfo.InvariantCulture), ExerciseName = name,
                SetNumber = n, IsObserved = true, RepsCompleted = 8, WeightKg = 10m, RirActual = 3,
                TechniqueAcceptable = true, CreatedAt = f.Now, UpdatedAt = f.Now
            }));
            await f.Db.SaveChangesAsync();
        }
        await Complete(first,3,3);
        await Complete(second,4,1);
        foreach (var (f,required,actual) in new[]{ (first,3,3),(second,4,1) })
        {
            async Task<(int,int,int)> Counts() => (
                await f.Db.ExerciseSetLogs.CountAsync(x=>x.UserId == f.UserId),
                await f.Db.WorkoutSessionLogs.CountAsync(x=>x.UserId == f.UserId),
                await f.Db.WorkoutCompletionDayCredits.CountAsync(x=>x.UserId == f.UserId));
            var before = await Counts();
            var preview = await new PostgresStrengthPlanPreviewSourceV020(f.Db).LoadAsync(f.UserId,CancellationToken.None);
            Assert.NotNull(preview);
            Assert.Equal(actual,preview.PriorObservedSets.Count);
            Assert.All(preview.PriorObservedSets,x=>
            {
                Assert.Equal(f.SessionId,x.SessionId);
                Assert.Equal(f.DayId,x.Prescription?.DayId);
                Assert.Equal(required,x.Prescription?.RequiredWorkingSets);
                Assert.Equal(8,x.Prescription?.MinimumReps);
            });
            Assert.Equal(before,await Counts());
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required DbContextOptions<PostgresDbContext> Options { get; init; }
        public required PostgresDbContext Db { get; init; }
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid DayId { get; } = Guid.NewGuid();
        public Guid SessionId { get; } = Guid.NewGuid();
        public Guid ExerciseRowId { get; } = Guid.NewGuid();
        public int ExerciseId { get; private set; }
        public DateTime Now { get; } = DateTime.UtcNow;
        public DateOnly Today => DateOnly.FromDateTime(Now);
        public int StableDayId => PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(DayId);
        public PostgresWorkoutActiveSessionStore Sessions => new(Db, new PostgresIdempotencyExecutor(), TimeProvider.System);

        public async Task<WorkoutDayRecord> PendingDayAsync()
        {
            var session = await Db.WorkoutSessionLogs.SingleAsync(row => row.Id == SessionId);
            session.IsDeleted = true;
            return await Db.WorkoutDays.SingleAsync(row => row.Id == DayId);
        }

        public Task<DashboardOverviewResponse> LoadTodayAsync() =>
            new PostgresDashboardOverviewStore(Db, new PostgresNutritionTargetProjectionStore(Db), TimeProvider.System)
                .LoadOverviewAsync(UserId, Today, "UTC");

        public static async Task<Fixture> CreateAsync()
        {
            var connection = Environment.GetEnvironmentVariable("MC_REGISTRATION_WRITE_TEST_POSTGRES");
            var parsed = new NpgsqlConnectionStringBuilder(connection);
            Assert.Equal("127.0.0.1", parsed.Host);
            Assert.StartsWith("mc_test_", parsed.Database, StringComparison.Ordinal);
            var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
            var fixture = new Fixture { Options = options, Db = new PostgresDbContext(options) };
            var db = fixture.Db;
            var user = fixture.UserId;
            var now = fixture.Now;
            var plan = Guid.NewGuid();
            await SyntheticTenantSession.SetAsync(db, user);
            fixture.ExerciseId = await db.WorkoutExerciseDefinitions.OrderBy(item => item.Id).Select(item => item.Id).FirstAsync();
            db.Users.Add(new UserRecord
            {
                Id = user,
                Email = $"v2-terminal-{user:N}@example.invalid",
                Username = $"v2_{user:N}",
                CredentialType = "Password",
                PasswordHash = "synthetic-hash",
                CreatedAt = now,
                UpdatedAt = now,
                IsOnboardingComplete = true
            });
            db.UserProfiles.Add(new UserProfileRecord
            {
                Id = Guid.NewGuid(),
                UserId = user,
                Name = "Synthetic V2",
                DateOfBirth = new DateOnly(1990, 1, 1),
                Height = 170m,
                Weight = 65m,
                Goal = "Strength",
                EquipmentLevel = "FullGym",
                TrainingExperienceLevel = "Beginner",
                UpdatedAt = now
            });
            db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
            {
                Id = Guid.NewGuid(),
                UserId = user,
                TimeZoneId = "UTC",
                BaselineExperience = TrainingExperienceLevel.Beginner,
                EffectiveExperience = TrainingExperienceLevel.Beginner
            });
            db.WorkoutPlans.Add(new WorkoutPlanRecord { Id = plan, UserId = user, Name = "Synthetic V2 plan", IsActive = true, CreatedAt = now });
            db.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = fixture.DayId,
                UserId = user,
                WorkoutPlanId = plan,
                Date = fixture.Today,
                DayOfWeek = (int)fixture.Today.DayOfWeek,
                Name = "Synthetic V2 session",
                WorkoutType = "Strength",
                ActivityTypeId = (int)WorkoutActivityType.GeneralStrength
            });
            db.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
            {
                Id = fixture.ExerciseRowId,
                UserId = user,
                WorkoutDayId = fixture.DayId,
                ExerciseId = fixture.ExerciseId,
                Sets = 2,
                Reps = 10
            });
            var snapshot = new PlannedPrescriptionSnapshot(fixture.DayId, "Synthetic V2 session", "Strength",
                (int)WorkoutActivityType.GeneralStrength, null,
                [new PlannedExerciseSnapshot(fixture.ExerciseRowId, fixture.ExerciseId, 2, 0, 10, null, false)]);
            db.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
            {
                Id = fixture.SessionId,
                UserId = user,
                PlannedWorkoutDayId = fixture.DayId,
                WorkoutName = "Synthetic V2 session",
                StartedAt = now.AddMinutes(-2),
                PlannedLocalDate = fixture.Today,
                PlannedTimeZoneId = "UTC",
                PlannedTimeZoneVersion = 0,
                ConfirmedActiveSeconds = 60,
                PlannedPrescriptionSnapshotJson = snapshot.Serialize(),
                CreatedAt = now,
                UpdatedAt = now
            });
            await db.SaveChangesAsync();
            return fixture;
        }

        public async ValueTask DisposeAsync()
        {
            await Db.Users.Where(item => item.Id == UserId).ExecuteDeleteAsync();
            await Db.DisposeAsync();
        }
    }
}
