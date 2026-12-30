using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>Owner rule: a logged injury removes only the exercises that load that area. Never the day, the plan or the
/// start. Every case goes through the real sign-up, injury, plan, detail and start routes.</summary>
public sealed class InjuredExerciseStartTests : IClassFixture<ReviewedFullBodyFloorFixture>
{
    private static readonly DateOnly Today = FreshAccountJourney.Monday;

    [PostgresTheory]
    [InlineData(InjuryFlag.Knee)]
    [InlineData(InjuryFlag.Shoulder)]
    [InlineData(InjuryFlag.LowBack)]
    public Task An_injury_logged_today_keeps_only_its_exercises_out_of_todays_session(InjuryFlag site) =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "injury-first");
            await using var db = await OpenAsync(plan);
            var stored = await StoredAsync(db, plan);
            Assert.NotEmpty(stored);
            var affected = stored.Where(row => (row.Sites & site) != 0).ToArray();
            await LogInjuryAsync(http, Guid.NewGuid(), site);

            var again = await FreshAccountJourney.ResolveAsync(http, "injury-read");
            Assert.True(again.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted,
                string.Join(',', again.ReasonCodes));
            var shown = await DetailAsync(http, plan);
            var started = await StartAsync(http, plan);
            var frozen = await FrozenAsync(db, started.SessionId);

            Assert.DoesNotContain(frozen, row => (row.Sites & site) != 0);
            Assert.All(stored.Except(affected), row => Assert.Contains(frozen, item => item.ExerciseId == row.ExerciseId));
            Assert.InRange(frozen.Length, stored.Length - affected.Length, stored.Length);
            Assert.Equal(frozen.Select(row => row.ExerciseId).Order(), shown.Exercises.Select(row => row.ExerciseId).Order());
            await LogSetAsync(http, started.SessionId, frozen[0]);
            // The saved plan itself is untouched.
            Assert.Equal(stored.Select(row => row.ExerciseId), (await StoredAsync(db, plan)).Select(row => row.ExerciseId));
        });

    /// <summary>Nothing else is allowed for her, so the affected exercise cannot be swapped: it is left out, and it is back
    /// once the injury is cleared.</summary>
    [PostgresFact]
    public Task Without_a_safe_swap_the_exercise_is_left_out_and_returns_when_the_injury_is_cleared() =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "injury-only");
            await using var db = await OpenAsync(plan);
            var stored = await StoredAsync(db, plan);
            var site = stored.Select(row => row.Sites).First(sites => sites != 0);
            site &= (InjuryFlag)(-(int)site);
            var owner = await OwnerAsync(db, plan);
            var used = await db.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == owner)
                .Select(row => row.ExerciseId).ToArrayAsync();
            var profile = await db.UserProfiles.SingleAsync(row => row.UserId == owner);
            var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking().ToArrayAsync();
            var codes = await db.Exercises.AsNoTracking().Where(row => used.Contains(row.Id)).Select(row => row.Code).ToArrayAsync();
            // Every unused exercise, and nothing she already does, is excluded: no other day can lend a swap either.
            profile.ExcludedStrengthExerciseIdsJson = JsonSerializer.Serialize(definitions.Where(row =>
                !codes.Contains("ENGINE_" + row.SourceExerciseId)).Select(row => row.Id));
            await db.SaveChangesAsync();
            var injury = Guid.NewGuid();
            await LogInjuryAsync(http, injury, site);

            var safe = stored.Where(row => (row.Sites & site) == 0).Select(row => row.ExerciseId).ToArray();
            var shown = await DetailAsync(http, plan);
            Assert.All(safe, id => Assert.Contains(shown.Exercises, item => item.ExerciseId == id));
            Assert.DoesNotContain(shown.Exercises, item => stored.Any(row => row.ExerciseId == item.ExerciseId && (row.Sites & site) != 0));

            await LogInjuryAsync(http, injury, site, cleared: true);
            Assert.Equal(stored.Select(row => row.ExerciseId).Order(),
                (await DetailAsync(http, plan)).Exercises.Select(item => item.ExerciseId).Order());

            await LogInjuryAsync(http, Guid.NewGuid(), site);
            var resolved = await FreshAccountJourney.ResolveAsync(http, "injury-only-read");
            Assert.True(resolved.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted,
                string.Join(',', resolved.ReasonCodes));
            var started = await StartAsync(http, plan);
            var frozen = await FrozenAsync(db, started.SessionId);
            Assert.DoesNotContain(frozen, row => (row.Sites & site) != 0);
            Assert.All(safe, id => Assert.Contains(frozen, item => item.ExerciseId == id));
            Assert.True(frozen.Length < stored.Length, "One exercise has no swap and is left out.");
            await LogSetAsync(http, started.SessionId, frozen[0]);
        });

    [PostgresFact]
    public Task When_every_exercise_is_affected_the_day_opens_as_a_light_day() =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            await ExcludeExercisesNoInjuryBlocksAsync(http);
            var plan = await FreshAccountJourney.ResolveAsync(http, "injury-all");
            await using var db = await OpenAsync(plan);
            Assert.NotEmpty(await StoredAsync(db, plan));
            await LogEverythingAsync(http);
            var resolved = await FreshAccountJourney.ResolveAsync(http, "injury-all-read");
            Assert.True(resolved.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted,
                string.Join(',', resolved.ReasonCodes));

            var shown = await DetailAsync(http, plan);
            Assert.False(shown.IsRestDay);
            Assert.Empty(shown.Exercises);
            var activity = Assert.Single(shown.Activities);
            Assert.Equal((int)WorkoutActivityType.GentleRecovery, (int)activity.ActivityType);
            Assert.True(activity.Prescription!.MainMinutes > 0);
            // Today and the week list show the same light day, not an empty strength session.
            var home = await http.GetFromJsonAsync<DashboardOverviewResponse>($"/api/v1/dashboard/overview?date={Today:yyyy-MM-dd}&timeZoneId=UTC");
            Assert.Equal(nameof(WorkoutType.Recovery), home!.WorkoutActivityTag);
            Assert.DoesNotContain("Strength", home.WorkoutSubtitle, StringComparison.Ordinal);
            Assert.Equal(nameof(WorkoutType.Recovery), (await ListedAsync(http, plan)).Entry.Tag);
            var started = await StartAsync(http, plan);
            Assert.Empty(await FrozenAsync(db, started.SessionId));
            var open = Assert.Single((await DetailAsync(http, plan)).Activities);
            Assert.Equal(activity.ActivityType, open.ActivityType);
        });

    /// <summary>Owner rule: the advice to avoid widens nothing. The exercises that load the area are out, and one that only
    /// shares a movement pattern with them stays.</summary>
    [PostgresTheory]
    [InlineData(InjuryFlag.Knee)]
    [InlineData(InjuryFlag.Shoulder)]
    public Task Advice_to_avoid_blocks_only_the_exercises_that_load_the_area(InjuryFlag site) =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "injury-advice");
            await using var db = await OpenAsync(plan);
            await LogInjuryAsync(http, Guid.NewGuid(), site, avoid: true);
            var injured = await InjuredExercises.LoadAsync(db, await OwnerAsync(db, plan), null, default);
            var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking().ToArrayAsync();

            Assert.Equal(definitions.Where(row => (row.Contraindications & site) != 0).Select(row => row.Id).Order(),
                definitions.Where(row => injured.Affects("MC-V2", null, row.Id)).Select(row => row.Id).Order());
            if (site == InjuryFlag.Knee)
                Assert.All(new[] { "Lat Pulldown", "Dead Bug" }, name =>
                    Assert.False(injured.Affects("MC-V2", null, definitions.Single(row => row.Name == name).Id), name));
        });

    /// <summary>A movement she says makes it worse stays blocked as a whole pattern.</summary>
    [PostgresFact]
    public Task A_worsening_movement_answer_blocks_its_patterns() => FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
    {
        var plan = await FreshAccountJourney.ResolveAsync(http, "injury-trigger");
        await using var db = await OpenAsync(plan);
        await LogInjuryAsync(http, Guid.NewGuid(), InjuryFlag.Knee, avoid: true,
            trigger: nameof(InjuryWorseningTrigger.DeepKneeFlexion));
        var injured = await InjuredExercises.LoadAsync(db, await OwnerAsync(db, plan), null, default);
        var patterns = InjuryWorseningMovementRule.BlockedPatterns(InjuryWorseningTrigger.DeepKneeFlexion);
        var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking().ToArrayAsync();

        Assert.All(definitions.Where(row => patterns.Contains(row.Pattern)),
            row => Assert.True(injured.Affects("MC-V2", null, row.Id), row.Name));
    });

    /// <summary>The injuries come first and the plan second: she still gets a plan and can start it.</summary>
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_first_plan_is_made_and_starts_when_injuries_were_logged_before_it(bool everything) =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            if (everything)
            {
                await ExcludeExercisesNoInjuryBlocksAsync(http);
                await LogEverythingAsync(http);
            }
            else await LogInjuryAsync(http, Guid.NewGuid(), InjuryFlag.Shoulder, avoid: true);
            var plan = await FreshAccountJourney.ResolveAsync(http, "injury-before");
            Assert.True(plan.PlanId is not null, $"{plan.Outcome}: {string.Join(',', plan.ReasonCodes)}");
            await using var db = await OpenAsync(plan);
            var shown = await DetailAsync(http, plan);
            var frozen = await FrozenAsync(db, (await StartAsync(http, plan)).SessionId);
            Assert.DoesNotContain(frozen, row => (row.Sites & InjuryFlag.Shoulder) != 0);
            Assert.Equal(everything, frozen.Length == 0);
            Assert.NotEmpty(shown.Activities);
        });

    /// <summary>Cleared means cleared: the advice to avoid ends with the injury, and moving to another time zone, even one
    /// where the clearance day has not begun, does not bring it back.</summary>
    [PostgresTheory]
    [InlineData(null)]
    [InlineData("America/Toronto")]
    [InlineData("Pacific/Pago_Pago")]
    public Task A_cleared_injury_restricts_nothing(string? movedTo) => FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
    {
        var plan = await FreshAccountJourney.ResolveAsync(http, "injury-cleared");
        await using var db = await OpenAsync(plan);
        var owner = await OwnerAsync(db, plan);
        var stored = await StoredAsync(db, plan);
        var site = stored.Select(row => row.Sites).First(sites => sites != 0);
        site &= (InjuryFlag)(-(int)site);
        var injury = Guid.NewGuid();
        await LogInjuryAsync(http, injury, site, avoid: true);
        var hurt = (await DetailAsync(http, plan)).Exercises.Select(item => item.ExerciseId).ToHashSet();
        Assert.All(stored.Where(row => (row.Sites & site) != 0), row => Assert.DoesNotContain(row.ExerciseId, hurt));

        await LogInjuryAsync(http, injury, site, cleared: true, avoid: true);
        if (movedTo is not null)
        {
            using var moved = await http.PutAsJsonAsync("/api/v1/workouts/foreground-timezone",
                new WorkoutForegroundTimeZoneRequest(movedTo, 1, true));
            Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
            Assert.Equal(movedTo, (await db.WorkoutAccountPlanningStates.AsNoTracking().SingleAsync(row => row.UserId == owner)).TimeZoneId);
        }
        Assert.Equal(stored.Select(row => row.ExerciseId).Order(),
            (await DetailAsync(http, plan)).Exercises.Select(item => item.ExerciseId).Order());
        Assert.Equal(stored.Select(row => row.ExerciseId).Order(),
            (await FrozenAsync(db, (await StartAsync(http, plan)).SessionId)).Select(row => row.ExerciseId).Order());
    });

    /// <summary>A clearance dated tomorrow is not a clearance yet.</summary>
    [PostgresFact]
    public Task A_clearance_in_the_future_still_keeps_the_exercise_out() => FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
    {
        var plan = await FreshAccountJourney.ResolveAsync(http, "injury-future");
        await using var db = await OpenAsync(plan);
        var site = (await StoredAsync(db, plan)).Select(row => row.Sites).First(sites => sites != 0);
        site &= (InjuryFlag)(-(int)site);
        var injury = Guid.NewGuid();
        await LogInjuryAsync(http, injury, site);
        await LogInjuryAsync(http, injury, site, cleared: true);
        await db.WorkoutInjuryLogs.Where(row => row.Id == injury)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ClearedDate, Today.AddDays(1)));
        await db.WorkoutInjuryEpisodes.Where(row => row.InjuryLogId == injury)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ClearedOn, Today.AddDays(1)));
        Assert.DoesNotContain(await FrozenAsync(db, (await StartAsync(http, plan)).SessionId), row => (row.Sites & site) != 0);
    });

    /// <summary>Pain without an area and changed activity or HIIT answers stop neither the plan, the start nor the resume.</summary>
    [PostgresFact]
    public Task Pain_without_an_area_and_changed_answers_stop_nothing() => FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
    {
        var plan = await FreshAccountJourney.ResolveAsync(http, "answers-first");
        await using var db = await OpenAsync(plan);
        var owner = await OwnerAsync(db, plan);
        var state = db.WorkoutAccountPlanningStates.Where(row => row.UserId == owner);
        var stored = await StoredAsync(db, plan);
        using var checkIn = await http.PutAsJsonAsync("/api/v1/check-ins",
            new { id = Guid.NewGuid(), date = Today, pain = 4 });
        Assert.True(checkIn.IsSuccessStatusCode, await checkIn.Content.ReadAsStringAsync());
        // The mark changed answers leave until the background job, which runs on the real clock, has rebuilt the plan.
        await state.ExecuteUpdateAsync(set => set.SetProperty(row => row.SafetyRegenerationPending, true));

        var again = await FreshAccountJourney.ResolveAsync(http, "answers-read");
        Assert.True(again.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted,
            string.Join(',', again.ReasonCodes));
        Assert.False(again.RequiresSafetyReview);
        await state.ExecuteUpdateAsync(set => set.SetProperty(row => row.SafetyRegenerationPending, true));
        var session = (await StartAsync(http, again)).SessionId;
        Assert.Equal(stored.Select(row => row.ExerciseId).Order(),
            (await FrozenAsync(db, session)).Select(row => row.ExerciseId).Order());
        await AnswerAsync(true);
        await AnswerAsync(false);
        await state.ExecuteUpdateAsync(set => set.SetProperty(row => row.SafetyRegenerationPending, true));
        using var resumed = await http.PostAsJsonAsync($"/api/v1/workouts/sessions/{session}/timing/resume",
            new { idempotencyKey = Guid.NewGuid().ToString("N") });
        Assert.True(resumed.IsSuccessStatusCode, $"{resumed.StatusCode} {await resumed.Content.ReadAsStringAsync()}");
        await LogSetAsync(http, session, stored[0]);

        async Task AnswerAsync(bool swims)
        {
            var version = (await state.AsNoTracking().SingleAsync()).AnswerVersion;
            using var saved = await http.PutAsJsonAsync("/api/v1/workouts/plan/answers", new SaveActivityAnswersRequest(version,
                [new(WorkoutActivityDto.Swimming, HasSwimmingFacilityAccess: swims, CanSwimIndependently: swims)], null)
            { HiitUnderlyingCardioActivity = swims ? null : WorkoutActivityDto.Cycling });
            Assert.True(saved.IsSuccessStatusCode, $"{saved.StatusCode} {await saved.Content.ReadAsStringAsync()}");
        }
    });

    /// <summary>A setting changed after the plan was saved never refuses the day, with or without an injury on top. What the
    /// opened day shows is what starts, and nothing that loads the injured area gets through.</summary>
    [PostgresTheory]
    [InlineData("equipment", false)]
    [InlineData("equipment", true)]
    [InlineData("minutes", false)]
    [InlineData("minutes", true)]
    [InlineData("exclusion", false)]
    [InlineData("exclusion", true)]
    [InlineData("everything-excluded", false)]
    [InlineData("everything-excluded", true)]
    [InlineData("past-date", false)]
    [InlineData("past-date", true)]
    public Task A_changed_setting_never_refuses_the_day(string change, bool hurt) =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "setting-first");
            await using var db = await OpenAsync(plan);
            var owner = await OwnerAsync(db, plan);
            var stored = await StoredAsync(db, plan);
            var site = stored.Select(row => row.Sites).Last(sites => sites != 0);
            site &= (InjuryFlag)(-(int)site);
            var profile = await db.UserProfiles.SingleAsync(row => row.UserId == owner);
            var day = FirstDay(plan);
            var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking().ToArrayAsync();
            var publics = await db.Exercises.AsNoTracking().ToDictionaryAsync(row => row.Id, row => row.Code);
            WorkoutExerciseDefinition Definition(int id) => definitions.Single(row => "ENGINE_" + row.SourceExerciseId == publics[id]);
            if (change == "equipment") profile.EquipmentLevel = nameof(Equipment.Bodyweight);
            if (change == "minutes") profile.ActivitySessionDurationsJson = "{\"GeneralStrength\":10}";
            if (change == "exclusion") profile.ExcludedStrengthExerciseIdsJson = JsonSerializer.Serialize(new[] { Definition(stored[0].ExerciseId).Id });
            if (change == "everything-excluded") profile.ExcludedStrengthExerciseIdsJson = JsonSerializer.Serialize(definitions.Select(row => row.Id));
            if (change == "past-date")
                await db.WorkoutDays.Where(row => row.Id == day).ExecuteUpdateAsync(set => set.SetProperty(row => row.Date, Today.AddDays(-3)));
            await db.SaveChangesAsync();
            if (hurt) await LogInjuryAsync(http, Guid.NewGuid(), site, avoid: true);
            if (change != "past-date")
            {
                var again = await FreshAccountJourney.ResolveAsync(http, "setting-read");
                Assert.True(again.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted,
                    string.Join(',', again.ReasonCodes));
            }

            var shown = await DetailAsync(http, plan);
            var frozen = await FrozenAsync(db, (await StartAsync(http, plan)).SessionId);
            Assert.NotEmpty(frozen);
            Assert.Equal(shown.Exercises.Select(row => row.ExerciseId).Order(), frozen.Select(row => row.ExerciseId).Order());
            if (hurt) Assert.DoesNotContain(frozen, row => (row.Sites & site) != 0);
            else if (change is "minutes" or "everything-excluded" or "past-date")
                Assert.Equal(stored.Select(row => row.ExerciseId).Order(), frozen.Select(row => row.ExerciseId).Order());
            if (change == "exclusion")
            {
                Assert.DoesNotContain(frozen, row => row.ExerciseId == stored[0].ExerciseId);
                Assert.All(stored.Skip(1).Where(row => !hurt || (row.Sites & site) == 0),
                    row => Assert.Contains(frozen, item => item.ExerciseId == row.ExerciseId));
            }
            if (change == "equipment")
                Assert.All(frozen, row => Assert.True(WorkoutExerciseV020CatalogMapper.Map(Definition(row.ExerciseId)).Candidate
                    .RequiredEquipment!.IsSubsetOf(StrengthPlanPreviewRule.AvailableEquipmentFor(Equipment.Bodyweight)), row.Name));
        });

    /// <summary>An injury or a setting that comes after a workout does not rewrite what she did.</summary>
    [PostgresFact]
    public Task A_finished_day_keeps_the_exercises_it_was_done_with() => FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
    {
        var plan = await FreshAccountJourney.ResolveAsync(http, "history-first");
        await using var db = await OpenAsync(plan);
        var session = (await StartAsync(http, plan)).SessionId;
        var done = await FrozenAsync(db, session);
        foreach (var row in done) await LogSetAsync(http, session, row);
        // The timed clock of a real finish is covered elsewhere; what matters here is that the session is over.
        var over = Today.ToDateTime(new TimeOnly(11, 0), DateTimeKind.Utc);
        await db.WorkoutSessionLogs.Where(row => row.Id == session).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.CompletedAt, over).SetProperty(row => row.TotalDurationSeconds, 1800));
        await LogEverythingAsync(http);
        var (entry, ids) = await ListedAsync(http, plan);
        Assert.True(entry.IsCompleted);
        Assert.Equal(done.Select(row => row.ExerciseId).Order(), ids.Order());
        Assert.Equal(done.Select(row => row.ExerciseId).Order(),
            (await DetailAsync(http, plan)).Exercises.Select(row => row.ExerciseId).Order());
    });

    /// <summary>HIIT answers that no longer qualify start the day as its underlying cardio, not a question without an end.
    /// Only an old confirmation of answers that do qualify is asked for.</summary>
    [PostgresTheory]
    [InlineData(2, true, nameof(WorkoutActivityDto.Cycling))]
    [InlineData(2, false, nameof(WorkoutActivityDto.Walking))]
    [InlineData(3, true, null)]
    public Task A_hiit_day_starts_easier_when_the_history_does_not_qualify(int sessions, bool hasCardio, string? expected) =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "hiit-first");
            await using var db = await OpenAsync(plan);
            await SaveHiitHistoryAsync(db, await OwnerAsync(db, plan), sessions, hasCardio);
            var day = await AddActivityDayAsync(db, plan, WorkoutActivityType.Hiit, 21.5m);
            var shown = await DetailAsync(http, day);
            using var started = await StartActivityAsync(http, day);
            if (expected is null)
            {
                Assert.Equal(WorkoutActivityDto.Hiit, Assert.Single(shown.Activities).ActivityType);
                Assert.Equal(HttpStatusCode.Conflict, started.StatusCode);
                Assert.Contains("WorkoutHiitHistoryConfirmationRequired", await started.Content.ReadAsStringAsync());
                return;
            }
            Assert.Equal(expected, Assert.Single(shown.Activities).ActivityType.ToString());
            Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync());
            var frozen = await ActivityAsync(db, started);
            Assert.Equal(expected, ((WorkoutActivityType)frozen.ActivityTypeId!).ToString());
            Assert.InRange(frozen.PlannedMainDurationMinutes!.Value, 1, 21.5m);
            Assert.Equal((int)WorkoutActivityType.Hiit,
                await db.WorkoutDays.AsNoTracking().Where(row => row.Id == day).Select(row => row.ActivityTypeId).SingleAsync());
        });

    /// <summary>A climbing day is stored as strength without exercise rows, and starts as climbing.</summary>
    [PostgresFact]
    public Task A_climbing_day_starts_as_climbing() => FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
    {
        var plan = await FreshAccountJourney.ResolveAsync(http, "climb-first");
        await using var db = await OpenAsync(plan);
        var day = await AddActivityDayAsync(db, plan, WorkoutActivityType.RockClimbing, 45);
        using var started = await StartActivityAsync(http, day);
        Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync());
        var frozen = await ActivityAsync(db, started);
        Assert.Equal((nameof(WorkoutType.Strength), (int)WorkoutActivityType.RockClimbing, 45m),
            (frozen.WorkoutType, frozen.ActivityTypeId, frozen.PlannedMainDurationMinutes));
        Assert.Empty(frozen.Exercises);
    });

    /// <summary>An active injury stops the activity it restricts and nothing else, also when it came after the plan.</summary>
    [PostgresTheory]
    [InlineData(WorkoutActivityType.Running, false)]
    [InlineData(WorkoutActivityType.RockClimbing, false)]
    [InlineData(WorkoutActivityType.Hiit, true)]
    [InlineData(WorkoutActivityType.Hiit, false)]
    public Task An_injury_stops_only_the_activity_it_restricts(WorkoutActivityType activity, bool hasCardio) =>
        FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
        {
            var plan = await FreshAccountJourney.ResolveAsync(http, "activity-first");
            await using var db = await OpenAsync(plan);
            await SaveHiitHistoryAsync(db, await OwnerAsync(db, plan), 3, hasCardio);
            var restricted = await AddActivityDayAsync(db, plan, activity, 21.5m);
            var free = await AddActivityDayAsync(db, plan, WorkoutActivityType.Cycling, 30);
            var injury = Guid.NewGuid();
            await LogInjuryAsync(http, injury, InjuryFlag.Knee | InjuryFlag.Wrist);

            using (var started = await StartActivityAsync(http, restricted))
            {
                if (hasCardio)
                {
                    Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync());
                    Assert.Equal((int)WorkoutActivityType.Cycling, (await ActivityAsync(db, started)).ActivityTypeId);
                    return;
                }
                Assert.Equal(HttpStatusCode.Conflict, started.StatusCode);
                Assert.Contains("WorkoutActivityNoLongerSafe", await started.Content.ReadAsStringAsync());
            }
            using (var other = await StartActivityAsync(http, free))
            {
                Assert.True(other.IsSuccessStatusCode, await other.Content.ReadAsStringAsync());
                var id = (await other.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!.SessionId;
                using var closed = await http.PostAsJsonAsync($"/api/v1/workouts/sessions/{id}/cancel",
                    new { idempotencyKey = Guid.NewGuid().ToString("N") });
                Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
            }
            if (activity == WorkoutActivityType.Hiit) return;
            await LogInjuryAsync(http, injury, InjuryFlag.Knee | InjuryFlag.Wrist, cleared: true);
            using var again = await StartActivityAsync(http, restricted);
            Assert.True(again.IsSuccessStatusCode, await again.Content.ReadAsStringAsync());
            Assert.Equal((int)activity, (await ActivityAsync(db, again)).ActivityTypeId);
        });

    /// <summary>A lighter day and an injury together: the shown day finds the same swap as the start and keeps its lighter
    /// dose. The reducer does not touch rolling plans today, so the lighter rows are made here.</summary>
    [PostgresFact]
    public Task A_lighter_day_with_an_injury_starts_with_the_exercises_it_showed() => FreshAccountJourney.RunAsync(Equipment.FullGym, async http =>
    {
        var plan = await FreshAccountJourney.ResolveAsync(http, "lighter-first");
        await using var db = await OpenAsync(plan);
        var day = FirstDay(plan);
        var stored = await StoredAsync(db, plan);
        var rows = await db.WorkoutDayExercises.AsNoTracking().Where(row => row.WorkoutDayId == day).OrderBy(row => row.Id).ToArrayAsync();
        // Find an area whose exercise has a swap, before the day gets lighter.
        InjuryFlag site = default;
        foreach (var candidate in stored.Select(row => row.Sites).Where(sites => sites != 0).Select(sites => sites & (InjuryFlag)(-(int)sites)).Distinct())
        {
            var probe = Guid.NewGuid();
            await LogInjuryAsync(http, probe, candidate);
            var shownIds = (await DetailAsync(http, plan)).Exercises.Select(row => row.ExerciseId).ToArray();
            if (shownIds.Except(stored.Select(row => row.ExerciseId)).Any() && rows.Any(row => row.Sets > 1 && shownIds.Contains(row.ExerciseId)))
            { site = candidate; break; }
            await LogInjuryAsync(http, probe, candidate, cleared: true);
        }
        Assert.NotEqual(default, site);
        var planned = await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == day);
        var lighter = rows.Select(InjuredExercises.Copy).ToArray();
        foreach (var row in lighter.Where(row => row.Sets > 1)) row.Sets--;
        List<WorkoutDayExerciseRecord> single, listed;
        await using (await db.Database.BeginTransactionAsync())
        {
            await SyntheticTenantSession.SetAsync(db, planned.UserId);
            var injured = await InjuredExercises.LoadAsync(db, planned.UserId, new Morning(), default);
            single = await injured.TrainableAsync(planned, lighter, default, rows);
            listed = await injured.TrainableAsync([planned], lighter, default, rows);
        }
        var frozen = await FrozenAsync(db, (await StartAsync(http, plan)).SessionId);
        Assert.Contains(frozen, row => stored.All(item => item.ExerciseId != row.ExerciseId));
        Assert.DoesNotContain(frozen, row => (row.Sites & site) != 0);
        foreach (var shown in new[] { single, listed })
        {
            Assert.Equal(frozen.Select(row => row.ExerciseId).Order(), shown.Select(row => row.ExerciseId).Order());
            Assert.All(shown, row => Assert.Equal(lighter.Single(item => item.Id == row.Id).Sets, row.Sets));
        }
    });

    private static async Task SaveHiitHistoryAsync(PostgresDbContext db, Guid owner, int sessions, bool hasCardio)
    {
        // No capture stamp: the answers were never confirmed for today.
        var answers = new SavedActivityAnswersDto(1, [], new HiitEligibilityEvidenceInputV020(null,
            [.. Enumerable.Range(1, 4).Select(week => new HiitAerobicWeekInputV020(week, sessions))], true))
        { HiitUnderlyingCardioActivity = hasCardio ? WorkoutActivityDto.Cycling : null };
        var json = JsonSerializer.Serialize(answers, JsonSerializerOptions.Web);
        await db.WorkoutAccountPlanningStates.Where(row => row.UserId == owner).ExecuteUpdateAsync(set => set.SetProperty(row => row.AnswersJson, json));
    }

    private static async Task<Guid> AddActivityDayAsync(PostgresDbContext db, RollingPlanResolutionResponse plan,
        WorkoutActivityType activity, decimal minutes)
    {
        var day = new WorkoutDayRecord
        {
            Id = Guid.NewGuid(), WorkoutPlanId = plan.PlanId!.Value, Date = Today, DayOfWeek = (int)Today.DayOfWeek,
            UserId = await OwnerAsync(db, plan),
            WorkoutType = activity == WorkoutActivityType.RockClimbing ? nameof(WorkoutType.Strength) : nameof(WorkoutType.Cardio),
            ActivityTypeId = (int)activity, Name = activity.ToString(), PlannedMainDurationMinutes = minutes
        };
        db.WorkoutDays.Add(day);
        await db.SaveChangesAsync();
        return day.Id;
    }

    private static Task<HttpResponseMessage> StartActivityAsync(HttpClient http, Guid day) =>
        http.PostAsJsonAsync("/api/v1/workouts/sessions/start", new StartWorkoutSessionCommand(Guid.NewGuid().ToString("N"),
            Guid.NewGuid(), "Workout", Today.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc),
            PlannedWorkoutDayId: PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day)));

    private static async Task<PlannedPrescriptionSnapshot> ActivityAsync(PostgresDbContext db, HttpResponseMessage started) =>
        PlannedPrescriptionSnapshot.Deserialize(await JsonAsync(db,
            (await started.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!.SessionId))!;

    private static Task<string?> JsonAsync(PostgresDbContext db, Guid session) => db.WorkoutSessionLogs.AsNoTracking()
        .Where(row => row.Id == session).Select(row => row.PlannedPrescriptionSnapshotJson).SingleAsync();

    private static async Task<(WorkoutListEntry Entry, IReadOnlyList<int> ExerciseIds)> ListedAsync(HttpClient http,
        RollingPlanResolutionResponse plan)
    {
        var week = (await http.GetFromJsonAsync<WorkoutOverviewResponse>($"/api/v1/workouts/overview?startDate={Today:yyyy-MM-dd}"))!;
        var id = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(FirstDay(plan));
        return (week.Workouts.Single(item => item.WorkoutDayId == id),
            week.ExercisePreviews?.SingleOrDefault(item => item.WorkoutDayId == id)?.ExerciseIds ?? []);
    }

    private sealed class Morning : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Today, new TimeOnly(10, 0), TimeSpan.Zero);
    }

    private sealed record Row(int ExerciseId, string Name, InjuryFlag Sites);

    /// <summary>A movement no recorded area loads would survive any injury, so she does not use those here.</summary>
    private static async Task ExcludeExercisesNoInjuryBlocksAsync(HttpClient http)
    {
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(TestPostgresConnection.Require("mc_test_")).Options);
        var owner = Guid.Parse(new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            http.DefaultRequestHeaders.Authorization!.Parameter).Subject);
        await db.Database.OpenConnectionAsync();
        await SyntheticTenantSession.SetAsync(db, owner);
        var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking().ToArrayAsync();
        (await db.UserProfiles.SingleAsync(row => row.UserId == owner)).ExcludedStrengthExerciseIdsJson =
            JsonSerializer.Serialize(definitions.Where(row => row.Contraindications == InjuryFlag.None).Select(row => row.Id));
        await db.SaveChangesAsync();
    }

    private static async Task LogEverythingAsync(HttpClient http)
    {
        foreach (var site in Enum.GetValues<InjuryFlag>().Where(site => site != InjuryFlag.None))
            await LogInjuryAsync(http, Guid.NewGuid(), site, avoid: true);
    }

    private static async Task LogInjuryAsync(HttpClient http, Guid id, InjuryFlag site, bool cleared = false, bool? avoid = null,
        string? trigger = null)
    {
        using var saved = await http.PutAsJsonAsync("/api/v1/injuries", new
        {
            id, siteFlag = (int)site, status = cleared ? "Cleared" : "Acute", since = Today, pain = cleared ? 0 : 3,
            date = Today, clinicianAdvisedAvoid = avoid, worseningTrigger = trigger
        });
        Assert.True(saved.IsSuccessStatusCode, $"{saved.StatusCode} {await saved.Content.ReadAsStringAsync()}");
    }

    private static Guid FirstDay(RollingPlanResolutionResponse plan)
    {
        var first = plan.Occurrences!.Where(item => !item.IsRest).OrderBy(item => item.LocalDate).First();
        Assert.Equal(Today, first.LocalDate);
        return first.OccurrenceId!.Value;
    }

    private static Task<WorkoutSessionDetailDto> DetailAsync(HttpClient http, RollingPlanResolutionResponse plan) =>
        DetailAsync(http, FirstDay(plan));

    private static async Task<WorkoutSessionDetailDto> DetailAsync(HttpClient http, Guid day)
    {
        using var response = await http.GetAsync($"/api/v1/workouts/day-sessions/{PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day)}");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<WorkoutSessionDetailDto>())!;
    }

    private static async Task<ActiveWorkoutSessionSnapshot> StartAsync(HttpClient http, RollingPlanResolutionResponse plan)
    {
        var day = FirstDay(plan);
        using var started = await http.PostAsJsonAsync("/api/v1/workouts/sessions/ready/start",
            new StartWorkoutSessionCommand(Guid.NewGuid().ToString("N"), Guid.NewGuid(), "Workout",
                Today.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc),
                PlannedWorkoutDayId: PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day),
                ReadyBinding: new ReadySessionBinding(plan.PlanId!.Value, plan.RevisionId!.Value, plan.PlanVersion!.Value, day)));
        Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync());
        return (await started.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!;
    }

    private static async Task LogSetAsync(HttpClient http, Guid session, Row exercise)
    {
        var set = Guid.NewGuid();
        using var logged = await http.PutAsJsonAsync($"/api/v1/workouts/sessions/{session}/sets", new
        {
            idempotencyKey = Guid.NewGuid().ToString("N"),
            set = new ActiveExerciseSetInput(set, exercise.ExerciseId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                exercise.Name, 1, 10, 10, null, false, 60)
        });
        Assert.True(logged.IsSuccessStatusCode, $"{logged.StatusCode} {await logged.Content.ReadAsStringAsync()}");
    }

    private static Task<Guid> OwnerAsync(PostgresDbContext db, RollingPlanResolutionResponse plan) =>
        db.WorkoutPlans.AsNoTracking().Where(row => row.Id == plan.PlanId).Select(row => row.UserId).SingleAsync();

    private static async Task<PostgresDbContext> OpenAsync(RollingPlanResolutionResponse plan)
    {
        var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(TestPostgresConnection.Require("mc_test_")).Options);
        var owner = await OwnerAsync(db, plan);
        await db.Database.OpenConnectionAsync();
        await SyntheticTenantSession.SetAsync(db, owner);
        return db;
    }

    private static async Task<Row[]> StoredAsync(PostgresDbContext db, RollingPlanResolutionResponse plan)
    {
        var day = FirstDay(plan);
        return await RowsAsync(db, await db.WorkoutDayExercises.AsNoTracking().Where(row => row.WorkoutDayId == day)
            .OrderBy(row => row.Id).Select(row => row.ExerciseId).ToArrayAsync());
    }

    private static async Task<Row[]> FrozenAsync(PostgresDbContext db, Guid session)
    {
        var json = await db.WorkoutSessionLogs.AsNoTracking().Where(row => row.Id == session)
            .Select(row => row.PlannedPrescriptionSnapshotJson).SingleAsync();
        return await RowsAsync(db, PlannedPrescriptionSnapshot.Deserialize(json)!.Exercises.Select(row => row.ExerciseId));
    }

    private static async Task<Row[]> RowsAsync(PostgresDbContext db, IEnumerable<int> publicIds)
    {
        var publics = await db.Exercises.AsNoTracking().ToDictionaryAsync(row => row.Id);
        var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking().Where(row => row.SourceExerciseId != null)
            .ToDictionaryAsync(row => "ENGINE_" + row.SourceExerciseId);
        return publicIds.Select(id => new Row(id, publics[id].Name, definitions[publics[id].Code].Contraindications)).ToArray();
    }
}
