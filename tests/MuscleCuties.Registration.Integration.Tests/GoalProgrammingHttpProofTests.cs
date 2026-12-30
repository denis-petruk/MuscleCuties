using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

using Xunit;
using Xunit.Abstractions;
using static MuscleCuties.Registration.Integration.Tests.ReadyWorkoutReadOnlyTests;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class GoalProgrammingHttpProofTests(ITestOutputHelper output)
{
    private const string Ready = "/api/v1/workouts/ready-preview";
    private const string Saved = "/api/v1/workouts/plan/strength-preview";

    [PostgresFact]
    public async Task MatchedGoalsChangeReturnedWorkWithoutChangingEitherAccount()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options);
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var marker = $"test-fixture-{Guid.NewGuid():N}";
        var clock = new MondayClock(); var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var readOnly = new Npgsql.NpgsqlConnectionStringBuilder(cs){Options="-c default_transaction_read_only=on"}.ConnectionString;
        var builder = Builder(readOnly); builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = ApiApplication.Build(builder, services => {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.AddSingleton<TimeProvider>(clock);
        });
        try
        {
            var sid = await Seed(db, a, day, true); await Seed(db, b, day, false);
            var other = await State(db, b);
            await SyntheticTenantSession.SetAsync(db, a);
            await db.UserProfiles.Where(x => x.UserId == a).ExecuteUpdateAsync(u => u
                .SetProperty(x => x.PreferredWorkoutActivityTypes, "GeneralStrength")
                .SetProperty(x => x.AvailableWorkoutWeekdaysJson, "[\"Monday\",\"Thursday\"]")
                .SetProperty(x => x.WorkoutWeekdaysAnswered,true)
                .SetProperty(x => x.TrainingExperienceLevel,"Beginner")
                .SetProperty(x => x.WorkoutDaysPerWeek, 2)
                .SetProperty(x => x.ActivitySessionDurationsJson, "{\"GeneralStrength\":90}"));
            foreach(var template in StrengthTemplateCatalog.Templates.Where(t=>t.TemplateId is "MC-FB-2D-A" or "MC-FB-2D-B"))
            {
                var slots = JsonSerializer.Serialize(template.Slots.ToDictionary(s=>s.SlotId,s=>s.SlotId=="knee-dominant"?1:0));
                var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(slots))).ToLowerInvariant();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO catalog.workout_template_volume_floors(template_id,template_version,minimum_working_sets,
                        minimum_exercises,slot_floors,reviewer,evidence_reference,evidence_sha256,reviewed_on)
                    VALUES ({template.TemplateId},{template.Version},1,1,{slots}::jsonb,{marker},'fictional goal proof',{digest},{day})
                    """);
            }
            await app.StartAsync();
            using var http = new HttpClient{BaseAddress=new Uri(Assert.Single(app.Urls))};
            http.DefaultRequestHeaders.Authorization = Bearer(a,sid);
            async Task<T> Post<T>(string route,object body)
            {
                using var res = await http.PostAsJsonAsync(route,body);
                Assert.True(res.IsSuccessStatusCode,$"{route}: {(int)res.StatusCode}");
                return (await res.Content.ReadFromJsonAsync<T>())!;
            }
            async Task SetSavedMinutes(int minutes)
            {
                await SyntheticTenantSession.SetAsync(db,a);
                await db.UserProfiles.Where(x=>x.UserId==a).ExecuteUpdateAsync(u=>u
                    .SetProperty(x=>x.ActivitySessionDurationsJson,$"{{\"GeneralStrength\":{minutes}}}"));
            }
            string[] goals = ["FatLoss","MuscleTone","Strength","MaintainHealth"];
            var rows = new Dictionary<string,(string Ready,string Saved)>();
            foreach (var goal in goals.Concat(goals.Reverse()))
            {
                await SyntheticTenantSession.SetAsync(db,a);
                await db.UserProfiles.Where(x=>x.UserId==a).ExecuteUpdateAsync(u=>u.SetProperty(x=>x.Goal,goal));
                var before = await State(db,a);
                var ready = await Post<ReadyWorkoutPreview>(Ready,new {localDate=day, maximumMinutes=60,activityIds=new[]{8},weekdays=new[]{1,4}});
                Assert.True(ready.NextAction=="StartSession",$"{goal} {ready.Outcome}: {string.Join(',',ready.Reasons)}");
                var rs = Assert.Single(ready.Sessions);
                var rm = rs.Movements.First(); var sets = rm.Sets.Where(s=>s.Kind=="Working").ToArray();
                var saved = await Post<StrengthPlanPreviewResponseV020>(Saved,new {activity=8,localDate=day,warmupMinutes=5,cooldownMinutes=5});
                Assert.True(saved.Status=="Feasible",$"{goal} {saved.Status}: {string.Join(',',saved.LimitationCodes)}; {string.Join(',',saved.AdvisoryCodes)}");
                Assert.NotNull(saved.GenerationV2);
                Assert.False(saved.StrengthStyleChoiceRequired); Assert.Equal(8,saved.EffectiveActivityTypeId);
                var sm = saved.Sessions.First().Slots.First();
                var session = saved.GenerationV2.Sessions.First(s=>s.Exercises.Count>0);
                var first=session.Exercises.First();
                Assert.Equal((first.ExerciseId,first.WorkingSets,first.MinRepetitions,first.MaxRepetitions,first.TargetRir,first.RestSeconds),
                    (sm.ExerciseId!.Value,sm.Sets!.Value,sm.MinimumRepetitions!.Value,sm.MaximumRepetitions!.Value,sm.RepetitionsInReserve!.Value,sm.RestSeconds!.Value));
                var row = ($"{rm.ExerciseId}:{sets.Length}x{sets[0].RepsMin}-{sets[0].RepsMax}@{sets[0].TargetRir};rest={sets[0].RestSeconds};finisher={rs.FinisherSeconds}",
                    $"{sm.ExerciseId}:{sm.Sets}x{sm.MinimumRepetitions}-{sm.MaximumRepetitions}@{sm.RepetitionsInReserve};rest={sm.RestSeconds};finisher={session.AttachedFinisher?.DurationMinutes??0}");
                output.WriteLine($"{goal} general strength: Ready {row.Item1}; saved {row.Item2}");
                Assert.Contains($"Goal{goal}",ready.Reasons); Assert.Contains($"Goal{goal}",saved.AdvisoryCodes);
                var expected = goal switch {"FatLoss" => (2,6,12,3), "MuscleTone" => (2,6,15,3),
                    "Strength" => (2,6,10,3), _ => (1,8,15,4)};
                Assert.Equal(expected,(sets.Length,sets[0].RepsMin!.Value,sets[0].RepsMax!.Value,sets[0].TargetRir!.Value));
                Assert.Equal(expected,(sm.Sets.Value,sm.MinimumRepetitions.Value,sm.MaximumRepetitions.Value,sm.RepetitionsInReserve.Value));
                Assert.DoesNotContain("GoalPriorityLimited",saved.AdvisoryCodes);
                if (!rows.TryAdd(goal,row)) Assert.Equal(rows[goal],row);
                Assert.Equal(before, await State(db,a)); Assert.Equal(other,await State(db,b));

                // Goal rule: a goal is a preference and never drops a movement from a session. In 60 minutes the
                // longer FatLoss and MuscleTone sets do not hold every movement, so the plan keeps the movements
                // with the general 8-12 dose and says so. Strength and MaintainHealth still fit.
                await SetSavedMinutes(60);
                var beforeShort = await State(db,a);
                var shorter = await Post<StrengthPlanPreviewResponseV020>(Saved,new {activity=8,localDate=day,warmupMinutes=5,cooldownMinutes=5});
                Assert.Equal("Feasible",shorter.Status);
                var limited = goal is "FatLoss" or "MuscleTone";
                Assert.Equal(limited,shorter.AdvisoryCodes.Contains("GoalPriorityLimited"));
                var shortMain = shorter.Sessions.First().Slots.First();
                Assert.Equal(limited ? (2,8,12,3) : expected,(shortMain.Sets!.Value,shortMain.MinimumRepetitions!.Value,
                    shortMain.MaximumRepetitions!.Value,shortMain.RepetitionsInReserve!.Value));
                Assert.All(shorter.GenerationV2!.Sessions,s=>Assert.InRange(s.EstimatedTotalMinutes,0.01m,60m));
                Assert.Equal(beforeShort, await State(db,a)); Assert.Equal(other,await State(db,b));
                await SetSavedMinutes(90);
            }
            var lastOwnerState = await State(db,a);
            async Task<ReadyWorkoutPreview> AtCap(int cap) => await Post<ReadyWorkoutPreview>(Ready,
                new {localDate=day, goal="MuscleTone", maximumMinutes=cap, activityIds=new[]{8},weekdays=new[]{1,4}});
            // Exact API-minute boundary on this reviewed fixture. Shared timing rule: 300 s preparation, then
            // (movement + 30 s transition + 75 s beginner warm-up) plus 5%: baseline 652.8 seconds vs preferred 678.
            var constrained = await AtCap(11);
            Assert.Equal("StartSession",constrained.NextAction);
            Assert.Equal(10.88m,Assert.Single(constrained.Sessions).EstimatedMinutes);
            Assert.Contains("GoalPriorityLimited",constrained.Reasons);
            Assert.DoesNotContain("GoalMuscleTone",constrained.Reasons);
            var fits = await AtCap(12);
            Assert.Equal(11.3m,Assert.Single(fits.Sessions).EstimatedMinutes);
            Assert.Contains("GoalMuscleTone",fits.Reasons);
            // Two sets no longer fit in 10 minutes, so each movement keeps one general-dose set: 476.4 seconds.
            var brief = await AtCap(10);
            var briefSession = Assert.Single(brief.Sessions);
            Assert.Equal(7.94m,briefSession.EstimatedMinutes);
            Assert.All(briefSession.Movements,m=>Assert.Single(m.Sets,s=>s.Kind=="Working"));
            Assert.Contains("GoalPriorityLimited",brief.Reasons);
            Assert.DoesNotContain("GoalMuscleTone",brief.Reasons);
            var noFit = await AtCap(7); Assert.Empty(noFit.Sessions);
            Assert.DoesNotContain(noFit.Reasons,c=>c.StartsWith("Goal",StringComparison.Ordinal));
            using var walkingRequest = new HttpRequestMessage(HttpMethod.Post,Ready){
                Content = JsonContent.Create(new {localDate=day, goal="MaintainHealth", maximumMinutes=30,activityIds=new[]{9},weekdays=new[]{1}})
            };
            walkingRequest.Headers.Add("X-Ready-Timed","1");
            using var walkingResponse = await http.SendAsync(walkingRequest);
            walkingResponse.EnsureSuccessStatusCode();
            var walking = (await walkingResponse.Content.ReadFromJsonAsync<ReadyWorkoutPreview>())!;
            Assert.Equal(9,Assert.Single(walking.Sessions).TimedActivity?.ActivityId);
            Assert.Contains("SelectedActivityFocus",walking.Reasons);
            Assert.DoesNotContain(walking.Reasons,r=>r.StartsWith("Goal",StringComparison.Ordinal));
            Assert.Equal(lastOwnerState,await State(db,a)); Assert.Equal(other,await State(db,b));
            Assert.Equal(4,rows.Values.Select(r=>r.Ready).Distinct().Count());
            Assert.Equal(4,rows.Values.Select(r=>r.Saved).Distinct().Count());

            // Preview cannot log or credit an attached walk. Both sides of this comparison use
            // the same strength cap and real HTTP path on the same synthetic account.
            async Task<StrengthPlanPreviewResponseV020> OptionalWalkPreview(string activities)
            {
                await SyntheticTenantSession.SetAsync(db, a);
                await db.UserProfiles.Where(x => x.UserId == a).ExecuteUpdateAsync(u => u
                    .SetProperty(x => x.PreferredWorkoutActivityTypes, activities)
                    .SetProperty(x => x.Goal, "MaintainHealth")
                    .SetProperty(x => x.ActivitySessionDurationsJson, """{"GeneralStrength":30,"Walking":20}"""));
                var state = await State(db, a);
                var result = await Post<StrengthPlanPreviewResponseV020>(Saved, new
                    { activity = 8, localDate = day, warmupMinutes = 5, cooldownMinutes = 5 });
                Assert.Equal("Feasible", result.Status);
                Assert.Equal(state, await State(db, a));
                Assert.Equal(other, await State(db, b));
                return result;
            }
            var plain = (await OptionalWalkPreview("GeneralStrength")).GenerationV2!.Sessions;
            var mixed = (await OptionalWalkPreview("GeneralStrength,Walking")).GenerationV2!.Sessions;
            var host = Assert.Single(mixed, s => s.AttachedFinisher is not null);
            var baseline = Assert.Single(plain, s => s.SessionIndex == host.SessionIndex);
            Assert.Null(baseline.AttachedFinisher);
            Assert.Equal(9, host.AttachedFinisher!.ActivityTypeId);
            Assert.Equal(20, host.AttachedFinisher.DurationMinutes);
            Assert.Equal(baseline.Exercises, host.Exercises);
            Assert.InRange(baseline.EstimatedTotalMinutes, 0.01m, 30m);
            Assert.Equal(baseline.EstimatedTotalMinutes + 20, host.EstimatedTotalMinutes);
            Assert.Equal(plain.Count, mixed.Count);

        }
        finally
        {
            await app.StopAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM catalog.workout_template_volume_floors WHERE reviewer={marker}");
            foreach(var id in new[]{a,b})
            {
                await SyntheticTenantSession.SetAsync(db,id);
                await db.WorkoutPlanRevisionsV02.Where(x=>x.UserId==id).ExecuteDeleteAsync();
                await db.WorkoutPlanProposalsV02.Where(x=>x.UserId==id).ExecuteDeleteAsync();
                await db.Users.Where(x=>x.Id==id).ExecuteDeleteAsync();
            }
        }
    }
}
