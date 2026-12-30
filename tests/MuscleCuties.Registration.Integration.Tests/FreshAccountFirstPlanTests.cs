using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MuscleCuties.Contracts.Account;
using MuscleCuties.Contracts.Onboarding;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Account.Registration;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Profile.ServerProfile;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Onboarding.Quiz;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>A new account, saved by the real sign-up store with the sign-up defaults, over real HTTP.</summary>
internal static class FreshAccountJourney
{
    internal static readonly DateOnly Monday = new(2026, 6, 1);

    internal static async Task RunAsync(Equipment equipment, Func<HttpClient, Task> journey, DateOnly? today = null,
        WorkoutActivityType[]? styles = null)
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options);
        var user = Guid.NewGuid();
        var family = Guid.NewGuid();
        await SyntheticTenantSession.SetAsync(db, user);
        var now = DateTime.UtcNow;
        db.Users.Add(new UserRecord
        {
            Id = user, Email = $"fresh-{user:N}@example.invalid", CredentialType = "Password",
            PasswordHash = "synthetic", CreatedAt = now, UpdatedAt = now
        });
        db.RefreshSessions.Add(new RefreshSessionRecord
        {
            Id = Guid.NewGuid(), UserId = user, FamilyId = family, TokenHash = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = now, ExpiresAtUtc = now.AddHours(1)
        });
        await db.SaveChangesAsync();
        try
        {
            Assert.NotNull(await new PostgresProfileDataStore(db, TimeProvider.System).LoadAsync(user, default));
            var store = new PostgresCompleteAccountRegistrationStore(db, TimeProvider.System);
            // The app reads the same questions through its own contract.
            var questions = (await store.LoadQuizQuestionsAsync(default)).Select(question => new QuizQuestionDto(
                question.Id, question.Question, question.OrderIndex, question.QuestionType, question.Answers.Select(
                    answer => new QuizAnswerDto(answer.Id, answer.Text, answer.OrderIndex, answer.MappedValue)).ToArray()))
                .ToArray();
            var answers = FreshJourneyQuizDefaults.Build(questions, UserGoal.Strength, "Follicular", equipment);
            var completed = await store.CompleteOnboardingAsync(user, new CompleteAccountOnboardingRequest(
                new ProfileSetupDraft("Synthetic", now.AddYears(-25), 174, 66, string.Empty, 28,
                    [.. (styles ?? [WorkoutActivityType.GeneralStrength]).Select(style => (int)style)], true), answers), default);
            Assert.Equal(CompleteAccountOnboardingStatus.Completed, completed.Status);

            var builder = ReadyWorkoutReadOnlyTests.Builder(cs);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var app = ApiApplication.Build(builder, services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.AddSingleton<TimeProvider>(new Morning(today ?? Monday));
            });
            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };
            http.DefaultRequestHeaders.Authorization = ReadyWorkoutReadOnlyTests.Bearer(user, family);
            // The app accepts the phone's time zone when it opens, before it asks for the plan.
            using var zone = await http.PutAsJsonAsync("/api/v1/workouts/foreground-timezone",
                new WorkoutForegroundTimeZoneRequest("UTC", 0, true));
            Assert.True(zone.IsSuccessStatusCode, await zone.Content.ReadAsStringAsync());
            await journey(http);
            await app.StopAsync();
        }
        finally
        {
            db.ChangeTracker.Clear();
            await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(user);
        }
    }

    internal static async Task<RollingPlanResolutionResponse> ResolveAsync(HttpClient http, string key,
        RollingFuturePreferenceDto? days = null, DateOnly? today = null, bool replace = false, bool confirmed = false)
    {
        using var response = await http.PostAsJsonAsync("/api/v1/workouts/plan/resolve",
            new ResolveWorkoutPlanRequest(today ?? Monday, "UTC", key, "rolling-catalog-1", null, null, confirmed,
                null, null, null, null, days, RollingPlanContract.SupportedVersion, replace));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
    }

    // Time passes between requests: the newest plan revision is the one saved last.
    private sealed class Morning(DateOnly day) : TimeProvider
    {
        private readonly global::System.Diagnostics.Stopwatch _elapsed = global::System.Diagnostics.Stopwatch.StartNew();
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(day, new TimeOnly(10, 0), TimeSpan.Zero) + _elapsed.Elapsed;
    }
}

public sealed class FreshAccountFirstPlanTests : IClassFixture<ReviewedFullBodyFloorFixture>
{
    [PostgresTheory]
    [InlineData(Equipment.FullGym)]
    [InlineData(Equipment.HomeDumbbellsBands)]
    public Task Sign_up_defaults_give_a_first_workout_she_can_start(Equipment equipment) =>
        FreshAccountJourney.RunAsync(equipment, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "fresh-first");
            await AssertStartsAsync(http, plan);
        });

    /// <summary>Heavy lifts has no reviewed prescription, so it must not stand in front of a style that has one.</summary>
    [PostgresTheory]
    [InlineData(WorkoutActivityType.GeneralStrength)]
    [InlineData(WorkoutActivityType.HighVolumeStrength)]
    public Task Heavy_lifts_with_another_style_still_gives_a_first_workout(WorkoutActivityType other) =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "fresh-heavy");
            await AssertStartsAsync(http, plan);
        }, styles: [WorkoutActivityType.StrengthHighIntensity, other]);

    [PostgresFact]
    public Task A_beginner_at_the_gym_gets_a_real_week_of_three_different_sessions() =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "fresh-week");
            await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
                .UseNpgsql(TestPostgresConnection.Require("mc_test_")).Options);
            var owner = await db.WorkoutPlans.AsNoTracking().Where(row => row.Id == plan.PlanId).Select(row => row.UserId).SingleAsync();
            await db.Database.OpenConnectionAsync();
            await SyntheticTenantSession.SetAsync(db, owner);
            var days = await db.WorkoutDays.AsNoTracking().Where(day => day.WorkoutPlanId == plan.PlanId &&
                day.PlannedMainDurationMinutes != null).OrderBy(day => day.Date).ToArrayAsync();
            Assert.Equal(3, days.Length);
            var sessions = new List<string[]>();
            foreach (var day in days)
            {
                Assert.InRange(day.PlannedMainDurationMinutes!.Value, 45 * 0.7m, 45);
                var rows = await db.WorkoutDayExercises.AsNoTracking().Where(row => row.WorkoutDayId == day.Id)
                    .OrderBy(row => row.Id).Join(db.Exercises, row => row.ExerciseId, exercise => exercise.Id,
                        (row, exercise) => new { row.Id, row.PlanningSlotId, row.Sets, exercise.Name }).OrderBy(row => row.Id).ToArrayAsync();
                Assert.Equal(6, rows.Length);
                Assert.All(rows, row => Assert.Equal(2, row.Sets));
                Assert.Equal("knee-dominant", rows[0].PlanningSlotId);
                Assert.Equal("trunk", rows[^1].PlanningSlotId);
                Assert.Empty(rows.Select(row => row.Name).Intersect(["Pull-Up", "Push-Up", "Bodyweight Squat", "Floor Glute Bridge"]));
                sessions.Add([.. rows.Select(row => row.Name)]);
            }
            Assert.Equal(3, sessions.Select(session => string.Join('|', session)).Distinct().Count());
        });

    /// <summary>What she compares is what she gets, and it is not the plan she already has.</summary>
    [PostgresTheory]
    [InlineData(Equipment.FullGym)]
    [InlineData(Equipment.HomeDumbbellsBands)]
    public Task A_different_plan_shows_its_real_facts_first_and_then_is_saved(Equipment equipment) =>
        FreshAccountJourney.RunAsync(equipment, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "fresh-different");
            var (before, minutes, saved) = await UpcomingAsync(plan.PlanId!.Value);

            var comparison = await FreshAccountJourney.ResolveAsync(http, "different-compare", replace: true);
            Assert.True(comparison.RequiresReplacementConfirmation, string.Join(',', comparison.ReasonCodes));
            var shown = comparison.Replacement!;
            Assert.Equal(3, shown.Current.WorkoutsPerWeek);
            Assert.Equal(minutes, (shown.Current.ShortestMinutes, shown.Current.LongestMinutes));
            Assert.NotEmpty(shown.Added);
            var untouched = await UpcomingAsync(plan.PlanId.Value);
            Assert.Equal(before, untouched.Names);
            Assert.Equal(saved, untouched.Snapshots);

            var replaced = await FreshAccountJourney.ResolveAsync(http, "different-confirm", replace: true, confirmed: true);
            Assert.Equal(2, replaced.PlanVersion);
            var after = await UpcomingAsync(plan.PlanId.Value);
            Assert.Equal((shown.Proposed.ShortestMinutes, shown.Proposed.LongestMinutes), after.Minutes);
            Assert.Equal(before.Except(shown.Removed).Union(shown.Added).Order(), after.Names);
            await AssertStartsAsync(http, replaced);
        });

    /// <summary>One suitable exercise per movement: the answer says so and nothing is written.</summary>
    [PostgresFact]
    public Task When_nothing_else_fits_the_plan_stays_and_no_confirmation_is_offered() =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "fresh-only");
            // She excludes everything the plan does not use, so no other exercise is left for any movement.
            await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
                .UseNpgsql(TestPostgresConnection.Require("mc_test_")).Options);
            var owner = await db.WorkoutPlans.AsNoTracking().Where(row => row.Id == plan.PlanId).Select(row => row.UserId).SingleAsync();
            await db.Database.OpenConnectionAsync();
            await SyntheticTenantSession.SetAsync(db, owner);
            var used = await db.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == owner)
                .Select(row => row.ExerciseId).ToArrayAsync();
            var profile = await db.UserProfiles.SingleAsync(row => row.UserId == owner);
            profile.ExcludedStrengthExerciseIdsJson = System.Text.Json.JsonSerializer.Serialize(await db.WorkoutExerciseDefinitions
                .AsNoTracking().Where(row => !db.Exercises.Any(e => used.Contains(e.Id) && e.Code == "ENGINE_" + row.SourceExerciseId))
                .Select(row => row.Id).ToArrayAsync());
            await db.SaveChangesAsync();
            var before = await UpcomingAsync(plan.PlanId!.Value);

            foreach (var confirmed in new[] { false, true })
            {
                var answer = await FreshAccountJourney.ResolveAsync(http, $"only-{confirmed}", replace: true, confirmed: confirmed);
                Assert.Contains(RollingPlanReason.NoDifferentPlan, answer.ReasonCodes);
                Assert.False(answer.RequiresReplacementConfirmation);
                Assert.Empty(answer.Replacement!.Added);
                var after = await UpcomingAsync(plan.PlanId.Value);
                Assert.Equal((before.Minutes, before.Snapshots), (after.Minutes, after.Snapshots));
                Assert.Equal(before.Names, after.Names);
            }
        });

    private static async Task<(string[] Names, (int, int) Minutes, int Snapshots)> UpcomingAsync(Guid planId)
    {
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(TestPostgresConnection.Require("mc_test_")).Options);
        var owner = await db.WorkoutPlans.AsNoTracking().Where(row => row.Id == planId).Select(row => row.UserId).SingleAsync();
        await db.Database.OpenConnectionAsync();
        await SyntheticTenantSession.SetAsync(db, owner);
        var days = await db.WorkoutDays.AsNoTracking().Where(day => day.WorkoutPlanId == planId &&
            day.PlannedMainDurationMinutes != null && !day.IsRemovedByUserAdjustment).ToArrayAsync();
        var ids = days.Select(day => day.Id).ToArray();
        var names = await db.WorkoutDayExercises.AsNoTracking().Where(row => ids.Contains(row.WorkoutDayId))
            .Join(db.Exercises, row => row.ExerciseId, exercise => exercise.Id, (_, exercise) => exercise.Name).Distinct().ToArrayAsync();
        var minutes = days.Select(day => (int)Math.Round(day.PlannedMainDurationMinutes!.Value, MidpointRounding.AwayFromZero)).ToArray();
        return ([.. names.Order()], (minutes.Min(), minutes.Max()),
            await db.WorkoutPlanSnapshots.CountAsync(row => row.PlanId == planId));
    }

    /// <summary>Plans saved before the session had an order list the same movements by slot name.</summary>
    [PostgresFact]
    public Task A_plan_stored_in_the_earlier_order_can_still_be_started() =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "fresh-order");
            await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
                .UseNpgsql(TestPostgresConnection.Require("mc_test_")).Options);
            var changed = 0;
            foreach (var row in await db.WorkoutPlanSnapshots.Where(row => row.PlanId == plan.PlanId).ToArrayAsync())
            {
                var json = System.Text.Json.Nodes.JsonNode.Parse(row.DecisionJson!)!;
                if (json["reviewedStrength"] is not System.Text.Json.Nodes.JsonObject stored) continue;
                foreach (var (_, session) in stored)
                {
                    session!["movements"] = new System.Text.Json.Nodes.JsonArray([.. session["movements"]!.AsArray()
                        .OrderBy(movement => (string)movement!["slotId"]!, StringComparer.Ordinal).Select(movement => movement!.DeepClone())]);
                    changed++;
                }
                row.DecisionJson = json.ToJsonString();
            }
            Assert.Equal(3, changed);
            await db.SaveChangesAsync();
            await AssertStartsAsync(http, plan);
        });

    [PostgresTheory]
    [InlineData(1, 0)] // Tuesday: first workout on Wednesday
    [InlineData(2, 0)] // Wednesday: today
    [InlineData(3, 0)] // Thursday: Friday
    [InlineData(4, 0)] // Friday: today
    [InlineData(5, 0)] // Saturday: next Monday
    [InlineData(2, 5)] // Monday to Friday, started on Wednesday
    [InlineData(3, 5)]
    public async Task A_plan_started_mid_week_has_its_first_workout_on_the_next_training_day(int offset, int daysPerWeek)
    {
        var today = FreshAccountJourney.Monday.AddDays(offset);
        DayOfWeek[] days = daysPerWeek == 5
            ? [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday]
            : [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday];
        var expected = Enumerable.Range(0, 7).Select(today.AddDays).First(day => days.Contains(day.DayOfWeek));
        await FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            if (daysPerWeek == 5)
                await SaveAsync(http, new(nameof(Equipment.FullGym), false, false, false, 45, true), [1, 2, 3, 4, 5]);
            var plan = await FreshAccountJourney.ResolveAsync(http, "fresh-midweek", null, today);
            Assert.True(plan.PlanId is not null, $"{plan.Outcome}: {string.Join(',', plan.ReasonCodes)}");
            Assert.Equal(expected, plan.Occurrences!.Where(item => !item.IsRest).Min(item => item.LocalDate));
            if (expected == today) await AssertStartsAsync(http, plan, today);
        }, today);
    }

    [PostgresFact]
    public Task No_equipment_names_the_checked_changes() =>
        FreshAccountJourney.RunAsync(Equipment.Bodyweight, async http =>
        {
            // A bodyweight account gets a usable default plan; the equipment choice is offered as a gentle prompt elsewhere.
            var plan = await FreshAccountJourney.ResolveAsync(http, "fresh-none");
            Assert.Null(plan.Setup);
            await AssertStartsAsync(http, plan);
        });

    /// <summary>With no signed floor the first plan is offered directly, and it must really start.</summary>
    [PostgresFact]
    public Task Without_a_signed_floor_the_first_plan_is_offered_and_starts() =>
        FreshAccountJourney.RunAsync(Equipment.Bodyweight, async http =>
        {
            // No signed floor and no equipment choice is a stop: the first plan is offered directly.
            await AssertStartsAsync(http, await FreshAccountJourney.ResolveAsync(http, "fresh-none"));
        });

    private static async Task SaveAsync(HttpClient http, RollingSetupOptionDto option, int[]? weekdays = null)
    {
        var profile = await http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/profile");
        var home = option.EquipmentLevel == nameof(Equipment.HomeDumbbellsBands);
        using var saved = await http.PutAsJsonAsync("/api/v1/profile/workout-preferences", new
        {
            expectedVersion = profile.GetProperty("version").GetInt32(),
            activityTypes = new[] { (int)WorkoutActivityType.GeneralStrength },
            availableWeekdays = weekdays ?? [1, 3, 5],
            activitySessionDurationsMinutes = new Dictionary<int, int>
                { [(int)WorkoutActivityType.GeneralStrength] = option.SessionMinutes },
            equipmentLevel = option.EquipmentLevel,
            equipmentCapabilities = new
            {
                hasConfirmedBandAnchor = option.HasConfirmedBandAnchor,
                hasDumbbells = home ? option.HasDumbbells : (bool?)null,
                hasBands = home ? option.HasBands : (bool?)null
            }
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
    }

    private static async Task AssertStartsAsync(HttpClient http, RollingPlanResolutionResponse plan,
        DateOnly? today = null)
    {
        Assert.True(plan.PlanId is not null, $"{plan.Outcome}: {string.Join(',', plan.ReasonCodes)}");
        Assert.True(plan.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted);
        Assert.Equal("StartSession", plan.NextAction);
        Assert.Null(plan.Setup);
        var first = plan.Occurrences!.Where(item => !item.IsRest).OrderBy(item => item.LocalDate).First();
        var day = today ?? FreshAccountJourney.Monday;
        Assert.Equal(day, first.LocalDate);
        using var started = await http.PostAsJsonAsync("/api/v1/workouts/sessions/ready/start",
            new StartWorkoutSessionCommand(Guid.NewGuid().ToString("N"), Guid.NewGuid(), "Workout",
                day.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc),
                PlannedWorkoutDayId: PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(first.OccurrenceId!.Value),
                ReadyBinding: new ReadySessionBinding(plan.PlanId!.Value, plan.RevisionId!.Value,
                    plan.PlanVersion!.Value, first.OccurrenceId.Value)));
        Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync());
    }
}

/// <summary>The production catalog today has no reviewed template minimum: a new account still gets a first plan.</summary>
public sealed class FreshAccountWithoutReviewedFloorsTests
{
    [PostgresTheory]
    [InlineData(Equipment.FullGym)]
    [InlineData(Equipment.Bodyweight)]
    public Task A_missing_signed_floor_does_not_block_the_first_plan(Equipment equipment) =>
        FreshAccountJourney.RunAsync(equipment, async http =>
        {
            var first = await FreshAccountJourney.ResolveAsync(http, "fresh-no-floors");
            Assert.NotNull(first.PlanId);
            Assert.NotEqual(RollingSetupNeed.NotOpenYet, first.Setup?.Need);
        });
}
