using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Xunit;
using Xunit.Abstractions;
using static MuscleCuties.Registration.Integration.Tests.ReadyWorkoutReadOnlyTests;

namespace MuscleCuties.Registration.Integration.Tests;

// The two authenticated preview routes stay read-only on the real PostgreSQL snapshot:
// a Saturday local day inside a Sunday UTC day keeps the accepted Saturday occurrence,
// respects explicit rest, attempts one full-body day, and never changes either owner.
public sealed class WeeklyPlanningReadOnlyTests(ITestOutputHelper output)
{
    private const string Ready = "/api/v1/workouts/ready-preview";
    private const string Saved = "/api/v1/workouts/plan/strength-preview";

    // Sunday 2026-01-11 03:30 UTC is Saturday 2026-01-10 22:30 in America/New_York.
    private sealed class SundayUtcSaturdayLocalClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 1, 11, 3, 30, 0, TimeSpan.Zero);
    }

    [PostgresFact]
    public async Task PreviewRoutesKeepSaturdayOccurrenceAndBothOwnersUnchangedAcrossLocalWeekBoundary()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        var dbOptions = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options;
        await using var db = new PostgresDbContext(dbOptions);
        var ownerA = Guid.NewGuid();
        var ownerB = Guid.NewGuid();
        var clock = new SundayUtcSaturdayLocalClock();
        var localToday = new DateOnly(2026, 1, 10); // Saturday in the account zone.
        var utcToday = new DateOnly(2026, 1, 11);   // Sunday in UTC.
        var marker = $"test-fixture-{Guid.NewGuid():N}";
        var readOnly = new Npgsql.NpgsqlConnectionStringBuilder(cs) { Options = "-c default_transaction_read_only=on" }
            .ConnectionString;
        var builder = Builder(readOnly);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = ApiApplication.Build(builder, services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.AddSingleton<TimeProvider>(clock);
        });
        try
        {
            // The real seeded catalog has no reviewed floors; this transaction-free test database
            // receives one fictional proof row for a full-body template, removed below. One reviewed
            // template keeps unknown availability on the proven single undated path; both templates
            // on the full seeded catalog exceed the existing weekly raw-option work bound.
            foreach (var template in StrengthTemplateCatalog.Templates
                         .Where(t => t.TemplateId == "MC-FB-2D-A"))
            {
                var slots = JsonSerializer.Serialize(template.Slots.ToDictionary(
                    slot => slot.SlotId, slot => slot.SlotId == "knee-dominant" ? 1 : 0));
                var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(slots))).ToLowerInvariant();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO catalog.workout_template_volume_floors(template_id,template_version,minimum_working_sets,
                        minimum_exercises,slot_floors,reviewer,evidence_reference,evidence_sha256,reviewed_on)
                    VALUES ({template.TemplateId},{template.Version},1,1,{slots}::jsonb,{marker},
                        'fictional weekly read-only proof',{digest},{localToday})
                    """);
            }

            var sidA = await Seed(db, ownerA, localToday, true);
            await SyntheticTenantSession.SetAsync(db, ownerA);
            var planA = await db.WorkoutPlans.AsNoTracking()
                .Where(row => row.UserId == ownerA && row.IsActive).Select(row => row.Id).SingleAsync();
            var revisionA = await db.WorkoutPlanRevisionsV02.AsNoTracking()
                .Where(row => row.UserId == ownerA && row.PlanId == planA).Select(row => row.Id).SingleAsync();
            await db.UserProfiles.Where(row => row.UserId == ownerA).ExecuteUpdateAsync(update => update
                .SetProperty(row => row.Goal, "Strength")
                .SetProperty(row => row.DateOfBirth, new DateOnly(1990, 1, 1))
                .SetProperty(row => row.EquipmentLevel, "FullGym")
                .SetProperty(row => row.TrainingExperienceLevel, "Beginner")
                .SetProperty(row => row.WorkoutWeekdaysAnswered, true)
                .SetProperty(row => row.AvailableWorkoutWeekdaysJson, "[\"Monday\",\"Thursday\",\"Saturday\"]")
                .SetProperty(row => row.PreferredWorkoutActivityTypes, "GeneralStrength,Walking")
                .SetProperty(row => row.ActivitySessionDurationsJson, "{\"GeneralStrength\":30,\"Walking\":20}")
                .SetProperty(row => row.RequestedActivitySessionsPerWeekJson, "{\"GeneralStrength\":2}")
                .SetProperty(row => row.WorkoutDaysPerWeek, 2));
            await db.WorkoutAccountPlanningStates.Where(row => row.UserId == ownerA).ExecuteUpdateAsync(update => update
                .SetProperty(row => row.TimeZoneId, "America/New_York")
                .SetProperty(row => row.TimeZoneVersion, 1));

            var legacyExerciseIds = await db.Exercises.AsNoTracking().OrderBy(row => row.Id)
                .Select(row => row.Id).Take(2).ToArrayAsync();
            Assert.Equal(2, legacyExerciseIds.Length);
            var mondayA = new WorkoutDayRecord
            {
                Id = Guid.NewGuid(), UserId = ownerA, WorkoutPlanId = planA, DayOfWeek = (int)DayOfWeek.Monday,
                WorkoutType = nameof(WorkoutType.Strength), Name = "Synthetic Monday A", WeekIndex = 0,
                Date = new DateOnly(2026, 1, 5), DayOrder = 0, ActivityTypeId = 8, PlannedMainDurationMinutes = 30
            };
            var thursdayMissed = new WorkoutDayRecord
            {
                Id = Guid.NewGuid(), UserId = ownerA, WorkoutPlanId = planA, DayOfWeek = (int)DayOfWeek.Thursday,
                WorkoutType = nameof(WorkoutType.Strength), Name = "Synthetic missed Thursday", WeekIndex = 0,
                Date = new DateOnly(2026, 1, 8), DayOrder = 1, ActivityTypeId = 8, PlannedMainDurationMinutes = 30
            };
            var saturdayB = new WorkoutDayRecord
            {
                Id = Guid.NewGuid(), UserId = ownerA, WorkoutPlanId = planA, DayOfWeek = (int)DayOfWeek.Saturday,
                WorkoutType = nameof(WorkoutType.Strength), Name = "Synthetic Saturday B", WeekIndex = 0,
                Date = localToday, DayOrder = 2, ActivityTypeId = 8, PlannedMainDurationMinutes = 30
            };
            var futureRest = new WorkoutDayRecord
            {
                Id = Guid.NewGuid(), UserId = ownerA, WorkoutPlanId = planA, DayOfWeek = (int)DayOfWeek.Thursday,
                WorkoutType = nameof(WorkoutType.Rest), Name = "Synthetic future rest", WeekIndex = 1,
                Date = new DateOnly(2026, 1, 15), DayOrder = 0
            };
            db.WorkoutDays.AddRange(mondayA, thursdayMissed, saturdayB, futureRest);
            foreach (var day in new[] { mondayA, thursdayMissed, saturdayB })
            {
                db.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
                {
                    Id = Guid.NewGuid(), UserId = ownerA, WorkoutDayId = day.Id,
                    ExerciseId = legacyExerciseIds[0], Sets = 3, Reps = 10
                });
                db.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
                {
                    Id = Guid.NewGuid(), UserId = ownerA, WorkoutDayId = day.Id,
                    ExerciseId = legacyExerciseIds[1], Sets = 2, Reps = 10
                });
            }
            db.WorkoutLogs.Add(new WorkoutLogRecord
            {
                Id = Guid.NewGuid(), UserId = ownerA, WorkoutDayId = mondayA.Id,
                Date = new DateOnly(2026, 1, 5), CompletionPercent = 100,
                CreatedAt = new DateTime(2026, 1, 5, 18, 0, 0, DateTimeKind.Utc)
            });
            await db.SaveChangesAsync();

            var sidB = await Seed(db, ownerB, utcToday, true);
            await SyntheticTenantSession.SetAsync(db, ownerB);
            var planB = await db.WorkoutPlans.AsNoTracking()
                .Where(row => row.UserId == ownerB && row.IsActive).Select(row => row.Id).SingleAsync();
            var revisionB = await db.WorkoutPlanRevisionsV02.AsNoTracking()
                .Where(row => row.UserId == ownerB && row.PlanId == planB).Select(row => row.Id).SingleAsync();
            await db.UserProfiles.Where(row => row.UserId == ownerB).ExecuteUpdateAsync(update => update
                .SetProperty(row => row.Goal, "MaintainHealth")
                .SetProperty(row => row.TrainingExperienceLevel, "Beginner")
                .SetProperty(row => row.PreferredWorkoutActivityTypes, "GeneralStrength")
                .SetProperty(row => row.ActivitySessionDurationsJson, "{\"GeneralStrength\":60}"));
            // WorkoutWeekdaysAnswered stays false with [] so this owner's availability is unknown.
            var otherOccurrence = new WorkoutDayRecord
            {
                Id = Guid.NewGuid(), UserId = ownerB, WorkoutPlanId = planB, DayOfWeek = (int)DayOfWeek.Sunday,
                WorkoutType = nameof(WorkoutType.Strength), Name = "Synthetic other owner Sunday",
                WeekIndex = 0, Date = utcToday, DayOrder = 0, ActivityTypeId = 8
            };
            db.WorkoutDays.Add(otherOccurrence);
            await db.SaveChangesAsync();

            var beforeA = await Workbook(db, ownerA);
            var beforeB = await Workbook(db, ownerB);

            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync(Ready, new { })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await http.PostAsJsonAsync(Saved, new { activity = 8, localDate = localToday })).StatusCode);

            async Task<(T Value, string Raw)> Post<T>(Guid owner, Guid sid, string route, object body)
            {
                http.DefaultRequestHeaders.Authorization = Bearer(owner, sid);
                using var response = await http.PostAsJsonAsync(route, body);
                var raw = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{route}: {(int)response.StatusCode} {raw}");
                return (JsonSerializer.Deserialize<T>(raw, JsonSerializerOptions.Web)!, raw);
            }

            // Ready route: Saturday 2026-01-10 local returns the accepted Saturday B occurrence
            // once, with the intended second-exposure gap reason but a legal StartSession.
            var firstReady = await Post<ReadyWorkoutPreview>(ownerA, sidA, Ready, new { activityIds = new[] { 8 } });
            var secondReady = await Post<ReadyWorkoutPreview>(ownerA, sidA, Ready, new { activityIds = new[] { 8 } });
            Assert.Equal(firstReady.Raw, secondReady.Raw);
            var ready = firstReady.Value;
            Assert.True(ready.Outcome is "Ready" or "Adapted", $"{ready.Outcome}: {string.Join(',', ready.Reasons)}");
            Assert.Equal("StartSession", ready.NextAction);
            Assert.Equal(localToday, ready.NextPermittedDate);
            var readySession = Assert.Single(ready.Sessions);
            Assert.Equal(localToday, readySession.LocalDate);
            Assert.NotEqual(utcToday, readySession.LocalDate);
            Assert.Equal(saturdayB.Id, readySession.AcceptedOccurrenceId);
            Assert.Equal(planA, ready.SourceActivePlanId);
            Assert.Equal(revisionA, ready.SourceActiveRevisionId);
            Assert.True(ready.CanStart(null));
            Assert.NotEmpty(readySession.Movements);
            var readyCoverage = Assert.IsType<WeeklyCoverageV020>(ready.WeeklyCoverage);
            Assert.True(readyCoverage.PhysicalWorkingSets > 0);
            Assert.Equal(1, readyCoverage.StrengthOccurrences);
            Assert.Equal(readySession.Movements.Sum(m => m.Sets.Count(s => s.Kind == "Working")),
                readyCoverage.PhysicalWorkingSets);
            Assert.Contains(readyCoverage.Regions, region => region.GapReason == "FewerThanTwoDeliveredOccurrences");
            output.WriteLine($"Ready Saturday: plan {planA}; revision {revisionA}; occurrence {readySession.AcceptedOccurrenceId}; " +
                $"occurrences {readyCoverage.StrengthOccurrences}; physical sets {readyCoverage.PhysicalWorkingSets}; " +
                $"gap regions {readyCoverage.Regions.Count(region => region.GapReason is not null)}");

            // Explicit rest on Thursday 2026-01-15 cannot start; the next permitted date is Saturday 2026-01-17.
            var rest = (await Post<ReadyWorkoutPreview>(ownerA, sidA, Ready,
                new { localDate = "2026-01-15", weekdays = new[] { 4, 6 } })).Value;
            Assert.Equal("ViewNextDate", rest.NextAction);
            Assert.Equal(new DateOnly(2026, 1, 17), rest.NextPermittedDate);
            var restSession = Assert.Single(rest.Sessions);
            Assert.Equal(new DateOnly(2026, 1, 17), restSession.LocalDate);
            Assert.Null(restSession.AcceptedOccurrenceId);
            Assert.False(rest.CanStart(null));
            Assert.DoesNotContain(rest.Sessions, session => session.LocalDate == new DateOnly(2026, 1, 15));

            // Saved route: one permitted Saturday is still a full-body attempt with an advisory
            // and the same bounded gap reason, never a Sunday UTC date.
            var singleBody = new
            {
                activity = 8,
                localDate = localToday,
                warmupMinutes = 5,
                cooldownMinutes = 5,
                requestedSessionsPerWeek = new Dictionary<int, int> { [8] = 1 },
                draftPreferences = new
                {
                    activityTypes = new[] { 8 },
                    availableWeekdays = new[] { 6 },
                    activitySessionDurationsMinutes = new Dictionary<int, int> { [8] = 60 },
                    equipmentLevel = "FullGym"
                }
            };
            var firstSingle = await Post<StrengthPlanPreviewResponseV020>(ownerA, sidA, Saved, singleBody);
            var secondSingle = await Post<StrengthPlanPreviewResponseV020>(ownerA, sidA, Saved, singleBody);
            Assert.Equal(firstSingle.Raw, secondSingle.Raw);
            var single = firstSingle.Value;
            Assert.Equal("Feasible", single.Status);
            var singlePlan = Assert.IsType<GenerationPlanV2>(single.GenerationV2);
            var singleStrength = Assert.Single(singlePlan.Sessions, session => session.Exercises.Count > 0);
            Assert.Equal(DayOfWeek.Saturday, singleStrength.Weekday);
            Assert.Equal(localToday, singleStrength.LocalDate);
            Assert.Contains(singleStrength.Exercises, exercise => exercise.Pattern is
                nameof(MovementPattern.SquatPattern) or nameof(MovementPattern.Lunge) or
                nameof(MovementPattern.HipHinge) or nameof(MovementPattern.HipThrust));
            Assert.Contains(singleStrength.Exercises, exercise => exercise.Pattern is
                nameof(MovementPattern.HorizontalPush) or nameof(MovementPattern.VerticalPush));
            Assert.Contains(singleStrength.Exercises, exercise => exercise.Pattern is
                nameof(MovementPattern.HorizontalPull) or nameof(MovementPattern.VerticalPull));
            Assert.DoesNotContain(singlePlan.Sessions, session => session.LocalDate == utcToday);
            Assert.Contains(WorkoutGenerationEngineV2.OneDayFullBodyAdvisoryCode, single.AdvisoryCodes);
            Assert.Equal(planA, single.SourceActivePlanId);
            Assert.Equal(revisionA, single.SourceActiveRevisionId);
            var singleCoverage = Assert.IsType<WeeklyCoverageV020>(single.WeeklyCoverage);
            var singleRows = singlePlan.Sessions.Where(session => session.Exercises.Count > 0)
                .SelectMany(session => session.Exercises).ToArray();
            Assert.Equal(singleRows.Sum(exercise => exercise.WorkingSets), singleCoverage.PhysicalWorkingSets);
            Assert.Equal(1, singleCoverage.StrengthOccurrences);
            Assert.Contains(singleCoverage.Regions, region => region.GapReason == "FewerThanTwoDeliveredOccurrences");
            output.WriteLine($"Saved single Saturday: date {singleStrength.LocalDate}; working sets " +
                $"{singleCoverage.PhysicalWorkingSets}; advisories {string.Join(',', single.AdvisoryCodes)}");

            // Saved route with saved optional walking keeps its finisher without counting it as strength work.
            var savedBody = new { activity = 8, localDate = localToday, warmupMinutes = 5, cooldownMinutes = 5 };
            var firstSaved = await Post<StrengthPlanPreviewResponseV020>(ownerA, sidA, Saved, savedBody);
            var secondSaved = await Post<StrengthPlanPreviewResponseV020>(ownerA, sidA, Saved, savedBody);
            Assert.Equal(firstSaved.Raw, secondSaved.Raw);
            var saved = firstSaved.Value;
            Assert.Equal("Feasible", saved.Status);
            var savedPlan = Assert.IsType<GenerationPlanV2>(saved.GenerationV2);
            Assert.Equal(localToday, savedPlan.AnchorLocalDate);
            var savedStrength = savedPlan.Sessions.Where(session => session.Exercises.Count > 0).ToArray();
            Assert.NotEmpty(savedStrength);
            Assert.All(savedStrength, session =>
            {
                Assert.InRange(session.LocalDate.DayNumber, localToday.DayNumber, localToday.AddDays(6).DayNumber);
                Assert.Equal(session.Weekday, session.LocalDate.DayOfWeek);
                Assert.Contains(session.LocalDate.DayOfWeek,
                    new[] { DayOfWeek.Monday, DayOfWeek.Thursday, DayOfWeek.Saturday });
            });
            var host = Assert.Single(savedPlan.Sessions, session => session.AttachedFinisher is not null);
            Assert.Equal(9, host.AttachedFinisher!.ActivityTypeId);
            Assert.Equal(20, host.AttachedFinisher.DurationMinutes);
            var savedCoverage = Assert.IsType<WeeklyCoverageV020>(saved.WeeklyCoverage);
            Assert.Equal(savedStrength.SelectMany(session => session.Exercises).Sum(exercise => exercise.WorkingSets),
                savedCoverage.PhysicalWorkingSets);
            Assert.Equal(savedStrength.Select(session => session.LocalDate).Distinct().Count(),
                savedCoverage.StrengthOccurrences);
            output.WriteLine($"Saved default: anchor {savedPlan.AnchorLocalDate}; days " +
                $"{string.Join(',', savedStrength.Select(session => $"{session.Weekday}:{session.LocalDate}"))}; " +
                $"finisher {host.AttachedFinisher.ActivityTypeId}x{host.AttachedFinisher.DurationMinutes}; " +
                $"occurrences {savedCoverage.StrengthOccurrences}; physical sets {savedCoverage.PhysicalWorkingSets}");

            // Saved empty-weekday validation is unchanged and writes nothing.
            http.DefaultRequestHeaders.Authorization = Bearer(ownerA, sidA);
            using var emptyWeekdays = await http.PostAsJsonAsync(Saved, new
            {
                activity = 8,
                localDate = localToday,
                draftPreferences = new
                {
                    activityTypes = new[] { 8 },
                    availableWeekdays = Array.Empty<int>(),
                    activitySessionDurationsMinutes = new Dictionary<int, int> { [8] = 60 },
                    equipmentLevel = "FullGym"
                }
            });
            Assert.Equal(HttpStatusCode.BadRequest, emptyWeekdays.StatusCode);
            var invalidSaved = JsonSerializer.Deserialize<StrengthPlanPreviewResponseV020>(
                await emptyWeekdays.Content.ReadAsStringAsync(), JsonSerializerOptions.Web)!;
            Assert.Equal("InvalidInput", invalidSaved.Status);
            Assert.Contains("InvalidStrengthPreviewInput", invalidSaved.LimitationCodes);

            // Unknown availability gives an undated proven single (never a fake date or the other owner's IDs).
            var firstUnknown = await Post<ReadyWorkoutPreview>(ownerB, sidB, Ready, new { });
            var secondUnknown = await Post<ReadyWorkoutPreview>(ownerB, sidB, Ready, new { });
            Assert.Equal(firstUnknown.Raw, secondUnknown.Raw);
            var unknown = firstUnknown.Value;
            Assert.True(unknown.Outcome is "Ready" or "Adapted", $"{unknown.Outcome}: {string.Join(',', unknown.Reasons)}");
            Assert.Equal("ViewSequence", unknown.NextAction);
            Assert.Null(unknown.NextPermittedDate);
            var unknownSession = Assert.Single(unknown.Sessions);
            Assert.Equal(1, unknownSession.Sequence);
            Assert.Null(unknownSession.LocalDate);
            Assert.Null(unknownSession.AcceptedOccurrenceId);
            Assert.NotEmpty(unknownSession.Movements);
            Assert.Equal(planB, unknown.SourceActivePlanId);
            Assert.Equal(revisionB, unknown.SourceActiveRevisionId);
            Assert.NotEqual(planA, unknown.SourceActivePlanId);
            var unknownCoverage = Assert.IsType<WeeklyCoverageV020>(unknown.WeeklyCoverage);
            Assert.Equal(1, unknownCoverage.StrengthOccurrences);
            Assert.Equal(unknownSession.Movements.Sum(m => m.Sets.Count(s => s.Kind == "Working")),
                unknownCoverage.PhysicalWorkingSets);
            Assert.False(unknown.CanStart(null));
            Assert.DoesNotContain("2026-01-", firstUnknown.Raw);
            Assert.DoesNotContain(planA.ToString(), firstUnknown.Raw);
            Assert.DoesNotContain(revisionA.ToString(), firstUnknown.Raw);
            Assert.DoesNotContain(saturdayB.Id.ToString(), firstUnknown.Raw);
            output.WriteLine($"Unknown availability: sessions {unknown.Sessions.Count} undated; occurrences " +
                $"{unknownCoverage.StrengthOccurrences}; plan {unknown.SourceActivePlanId}");

            // Every preview call above used the read-only connection; both owners are byte-identical.
            Assert.Equal(beforeA, await Workbook(db, ownerA));
            Assert.Equal(beforeB, await Workbook(db, ownerB));

            // Existing agenda/overview read: Saturday 2026-01-10 is today in the account zone, the
            // missed Thursday and returning Saturday B keep their real rows, and no activity is
            // added on local Sunday 2026-01-11 or Monday 2026-01-12.
            await using var agendaDb = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
                .UseNpgsql(cs).Options);
            await SyntheticTenantSession.SetAsync(agendaDb, ownerA);
            var store = new PostgresWorkoutPlanAndSessionStore(agendaDb, clock);
            var overview = await store.LoadOverviewAsync(ownerA, new WorkoutOverviewRequest(localToday), default);
            var mondayStable = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(mondayA.Id);
            var thursdayStable = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(thursdayMissed.Id);
            var saturdayStable = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(saturdayB.Id);
            var activeEntries = overview.Workouts.Where(entry => !entry.IsRestDay).ToArray();
            Assert.Equal(3, activeEntries.Length);
            Assert.True(Assert.Single(activeEntries, entry => entry.WorkoutDayId == mondayStable).IsCompleted);
            Assert.False(Assert.Single(activeEntries, entry => entry.WorkoutDayId == thursdayStable).IsCompleted);
            var saturdayEntry = Assert.Single(activeEntries, entry => entry.WorkoutDayId == saturdayStable);
            Assert.False(saturdayEntry.IsCompleted);
            Assert.Equal(2, saturdayEntry.ExerciseCount);
            Assert.DoesNotContain(activeEntries, entry => entry.WorkoutDayId == 0);
            var todayEntry = overview.Schedule.Single(entry => entry.Date == localToday);
            Assert.True(todayEntry.IsToday);
            Assert.False(todayEntry.IsRestDay);
            Assert.Equal(saturdayStable, todayEntry.WorkoutDayId);
            Assert.False(todayEntry.IsCompleted);
            var scheduledSession = Assert.Single(todayEntry.Sessions!);
            Assert.Equal(saturdayStable, scheduledSession.WorkoutDayId);
            Assert.Equal(2, scheduledSession.DayOrder);
            Assert.True(overview.Schedule.Single(entry => entry.Date == new DateOnly(2026, 1, 5)).IsCompleted);
            Assert.False(overview.Schedule.Single(entry => entry.Date == new DateOnly(2026, 1, 8)).IsCompleted);
            var localSunday = overview.Schedule.Single(entry => entry.Date == utcToday);
            Assert.True(localSunday.IsRestDay);
            Assert.False(localSunday.IsToday);
            var nextMonday = overview.Schedule.Single(entry => entry.Date == localToday.AddDays(2));
            Assert.True(nextMonday.IsRestDay);
            Assert.Equal(0, nextMonday.WorkoutDayId);
            Assert.All(overview.Schedule.Where(entry => entry.Date > localToday && entry.Date <= localToday.AddDays(2)),
                entry => Assert.True(entry.IsRestDay));

            // The accepted Saturday B row, its dose and the single revision are still the same rows.
            await SyntheticTenantSession.SetAsync(db, ownerA);
            var persistedSaturday = await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == saturdayB.Id);
            Assert.Equal(localToday, persistedSaturday.Date);
            Assert.Equal((int)DayOfWeek.Saturday, persistedSaturday.DayOfWeek);
            Assert.Equal(planA, persistedSaturday.WorkoutPlanId);
            var persistedDose = await db.WorkoutDayExercises.AsNoTracking()
                .Where(row => row.UserId == ownerA && row.WorkoutDayId == saturdayB.Id).ToArrayAsync();
            Assert.Equal(2, persistedDose.Length);
            Assert.Equal(5, persistedDose.Sum(row => row.Sets));
            Assert.Equal(legacyExerciseIds.OrderBy(id => id), persistedDose.Select(row => row.ExerciseId).OrderBy(id => id));
            Assert.Equal(3, persistedDose.Single(row => row.ExerciseId == legacyExerciseIds[0]).Sets);
            Assert.Equal(2, persistedDose.Single(row => row.ExerciseId == legacyExerciseIds[1]).Sets);
            Assert.Equal(6, await db.WorkoutDayExercises.CountAsync(row => row.UserId == ownerA));
            Assert.Equal(1, await db.WorkoutPlanRevisionsV02.CountAsync(row => row.UserId == ownerA));
            Assert.Equal(1, await db.WorkoutLogs.CountAsync(row => row.UserId == ownerA));
            Assert.Equal(0, await db.WorkoutSessionLogs.CountAsync(row => row.UserId == ownerA));
            output.WriteLine($"Agenda: today {todayEntry.Date}; active days " +
                $"{string.Join(',', activeEntries.Select(entry => $"{entry.WorkoutDayId}:{entry.IsCompleted}"))}; " +
                $"Saturday B dose rows {persistedDose.Length} sets {persistedDose.Sum(row => row.Sets)}");
        }
        finally
        {
            await app.StopAsync();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM catalog.workout_template_volume_floors WHERE reviewer={marker}");
            foreach (var id in new[] { ownerA, ownerB })
            {
                await SyntheticTenantSession.SetAsync(db, id);
                await db.WorkoutPlanRevisionsV02.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.WorkoutPlanProposalsV02.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.Users.Where(row => row.Id == id).ExecuteDeleteAsync();
            }
        }
    }

    private static async Task<string> Workbook(PostgresDbContext db, Guid owner)
    {
        db.ChangeTracker.Clear();
        var state = await State(db, owner);
        return JsonSerializer.Serialize(new
        {
            state,
            dayExercises = await db.WorkoutDayExercises.AsNoTracking()
                .Where(row => row.UserId == owner).OrderBy(row => row.Id)
                .Select(row => new
                {
                    row.Id, row.WorkoutDayId, row.ExerciseId, row.Sets, row.Reps, row.OptionalSets,
                    row.IsOptional, row.IsRemovedByReadiness
                }).ToArrayAsync(),
            credits = await db.WorkoutCompletionDayCredits.AsNoTracking()
                .Where(row => row.UserId == owner).OrderBy(row => row.Id).ToArrayAsync()
        });
    }
}
