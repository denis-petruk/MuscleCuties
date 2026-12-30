using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.CheckInAndInjury;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.History;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Profile.ServerProfile;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.CheckInAndInjury;
using MuscleCuties.UseCases.Features.Cycle.History;
using MuscleCuties.UseCases.Features.Profile.ServerProfile;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// Pins the workout overview read to one query per table for the whole account instead of one query
/// per planned day. A 15-day plan used to read the profile, the active injuries, the pain-review date
/// and each plan's latest revision once for every eligible day.
/// </summary>
public sealed class WorkoutOverviewReadPersistenceTests(ITestOutputHelper output)
{
    private const string SyntheticDatabasePrefix = "mc_";
    private const int PlannedDays = 15;
    private const int AccessoryWorkingSets = 3;
    private const int AccessoryOptionalSets = 1;

    [PostgresFact]
    public async Task OverviewReadsAccountWideRowsOncePerAccount()
    {
        var connectionString = RequireSyntheticConnection();

        // The pinned clock below fixes the account's day, so no local date or midnight crossing moves it.
        var nowUtc = DateTime.UtcNow;
        var clock = new FixedClock(new DateTimeOffset(nowUtc, TimeSpan.Zero));
        var today = DateOnly.FromDateTime(nowUtc);
        var userId = Guid.CreateVersion7();
        await using var seed = new PostgresDbContext(
            new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);
        try
        {
            // The same data-bearing fixture the equivalence test uses, so the statement counts are measured
            // over rows the batched reads actually return instead of over empty sets.
            await SeedReadinessAccountAsync(seed, userId, today, nowUtc);

            var counter = new CommandCounter();
            var measuredOptions = new DbContextOptionsBuilder<PostgresDbContext>()
                .UseNpgsql(connectionString)
                .AddInterceptors(counter)
                .Options;
            await using var database = new PostgresDbContext(measuredOptions);
            var store = new PostgresWorkoutPlanAndSessionStore(database, clock);
            var stopwatch = Stopwatch.StartNew();
            await store.LoadOverviewAsync(userId, new WorkoutOverviewRequest(today));
            stopwatch.Stop();

            output.WriteLine($"overview statements={counter.Commands} elapsed_ms={stopwatch.Elapsed.TotalMilliseconds:F1}");
            foreach (var table in counter.Tables())
                output.WriteLine($"table={table.Key} statements={table.Value}");

            Assert.Equal(PlannedDays,
                await seed.WorkoutDays.AsNoTracking().CountAsync(day => day.UserId == userId));
            Assert.Equal(PlannedDays,
                await seed.WorkoutCycleReadinessOccurrences.AsNoTracking().CountAsync(row => row.UserId == userId));

            // Account-wide and batched rows are read a fixed number of times, not once per planned day: each
            // budget below is far under the 15 days the plan holds, so a per-day read fails here. The third profile
            // read is the current equipment and exclusions, which decide what every shown day holds.
            Assert.True(counter.CountFor("user_profiles") <= 3,
                $"user_profiles was read {counter.CountFor("user_profiles")} times.");
            Assert.True(counter.CountFor("workout_injury_logs") <= 3,
                $"workout_injury_logs was read {counter.CountFor("workout_injury_logs")} times.");
            Assert.True(counter.CountFor("workout_plan_revisions_v02") <= 1,
                $"workout_plan_revisions_v02 was read {counter.CountFor("workout_plan_revisions_v02")} times.");
            Assert.True(counter.CountFor("workout_account_planning_states") <= 6,
                $"workout_account_planning_states was read {counter.CountFor("workout_account_planning_states")} times.");
            Assert.True(counter.CountFor("daily_readiness_logs") <= 8,
                $"daily_readiness_logs was read {counter.CountFor("daily_readiness_logs")} times.");
            Assert.True(counter.CountFor("cycle_phase_logs") <= 4,
                $"cycle_phase_logs was read {counter.CountFor("cycle_phase_logs")} times.");
            Assert.True(counter.CountFor("cycle_logs") <= 4,
                $"cycle_logs was read {counter.CountFor("cycle_logs")} times.");
            Assert.True(counter.CountFor("symptom_logs") <= 3,
                $"symptom_logs was read {counter.CountFor("symptom_logs")} times.");
            // No active session is seeded, so the overview must not touch the completion-day credits at all;
            // one read per planned day would be 15.
            Assert.True(counter.CountFor("workout_completion_day_credits") <= 2,
                $"workout_completion_day_credits was read {counter.CountFor("workout_completion_day_credits")} times.");
            Assert.True(counter.CountFor("workout_day_exercises") <= 4,
                $"workout_day_exercises was read {counter.CountFor("workout_day_exercises")} times.");
            Assert.True(counter.Commands <= 40,
                $"The overview issued {counter.Commands} statements for {PlannedDays} planned days.");

            // The same day's data must fold to the same rows twice: a batched read that took the wrong
            // window would rewrite an occurrence on the second run.
            await AssertSecondReadRewritesNothingAsync(connectionString, userId, today, clock);
        }
        finally
        {
            await CleanupAsync(connectionString, userId);
        }
    }

    /// <summary>
    ///     Proves the batched cycle-readiness reads feed the same day-level prescription the per-day
    ///     read produces. A regression that took the first check-in instead of the highest
    ///     <c>PlanningRevision</c>, applied a phase from a cycle without a menstrual anchor, or shifted a
    ///     symptom or previous-pain window by a day passes the statement counts and fails here.
    /// </summary>
    [PostgresFact]
    public async Task BatchedReadinessReadsEqualThePerDayReads()
    {
        var connectionString = RequireSyntheticConnection();

        // The overview reconciles the account's calendar day in UTC, so the fixture uses UTC too.
        // A pinned clock: the test's day and every production sample agree for the whole run, so a
        // UTC-midnight crossing mid-test cannot flip a day from eligible to ineligible.
        var nowUtc = DateTime.UtcNow;
        var clock = new FixedClock(new DateTimeOffset(nowUtc, TimeSpan.Zero));
        var today = DateOnly.FromDateTime(nowUtc);
        var userId = Guid.CreateVersion7();
        await using var seed = new PostgresDbContext(
            new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);
        try
        {
            await SeedReadinessAccountAsync(seed, userId, today, nowUtc);
            var days = await seed.WorkoutDays.AsNoTracking()
                .Where(day => day.UserId == userId).OrderBy(day => day.Date).ToListAsync();
            Assert.Equal(PlannedDays, days.Count);
            var baselineByDayId = BaselinesFor(days, await seed.WorkoutDayExercises.AsNoTracking()
                .Where(row => row.UserId == userId).ToListAsync());

            await using var database = new PostgresDbContext(
                new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);
            await new PostgresWorkoutPlanAndSessionStore(database, clock).LoadOverviewAsync(userId,
                new WorkoutOverviewRequest(today));

            var perDayCommands = new CommandCounter();
            await using var standaloneReader = new PostgresDbContext(
                new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString)
                    .AddInterceptors(perDayCommands).Options);
            await SyntheticTenantSession.SetAsync(standaloneReader, userId);
            foreach (var day in days)
            {
                var targetDate = day.Date!.Value;

                // Standalone ApplyAsync is the per-day path: it reads its own check-in, phase, cycle,
                // estimate inputs and consent for this one date and returns them. Hashing exactly what it
                // read is the oracle for the batched fingerprint, and it never re-derives the gate.
                var perDay = await PostgresCycleReadinessPrescription.ApplyAsync(standaloneReader, userId,
                    targetDate, "UTC", nowUtc, baselineByDayId[day.Id], CancellationToken.None);
                if (targetDate == today)
                {
                    // Both readers must order the symptom inputs by record ID before hashing. A physical
                    // scan can coincidentally yield that order, so assert the SQL guarantee as well.
                    Assert.Equal(2, perDay.Inputs.Symptoms.Count);
                    Assert.Matches(@"(?im)^\s*ORDER BY\s+""?[\w]+""?\.""?id""?(?:\s|$)",
                        Assert.Single(perDayCommands.ForTable("symptom_logs")));

                    // The higher PlanningRevision must win the day: reading the lower row would report 1.
                    Assert.Equal(2, perDay.Prescription.DoseAdjustmentCheckInRevision ?? -1);
                    // The winning check-in scores into the lighter-session band, so the tier path must reduce
                    // one set from the day's optional accessory slot.
                    Assert.Equal(CycleReadinessPrescriptionRule.DailyReadinessAdjustment,
                        perDay.Prescription.DoseAdjustmentReasonCode);
                    var reduced = Assert.Single(perDay.Prescription.Exercises);
                    Assert.Equal(AccessoryWorkingSets - 1, reduced.Sets);
                    Assert.Equal(AccessoryOptionalSets, reduced.OptionalSets);
                }
                var stored = await seed.WorkoutCycleReadinessOccurrences.AsNoTracking()
                    .SingleAsync(row => row.UserId == userId && row.WorkoutDayId == day.Id);
                output.WriteLine($"day={targetDate:O} batched={stored.PrescriptionJson}");
                AssertSamePrescription(perDay.Prescription.Serialize(), stored.PrescriptionJson, $"{targetDate:O}");
                Assert.Equal(PostgresCycleReadinessReconciler.BuildInputFingerprint(perDay.Inputs),
                    stored.InputFingerprint);
            }

            // The estimate must actually answer a day: today+1 has no usable phase log, four anchored
            // starts agree and the profile allows the adjustment, so its phase is estimated, not dropped.
            var estimated = await seed.WorkoutCycleReadinessOccurrences.AsNoTracking()
                .SingleAsync(row => row.UserId == userId && row.LocalDate == today.AddDays(1));
            var estimatedPrescription = PlannedPrescriptionSnapshot.Deserialize(estimated.PrescriptionJson)!;
            Assert.NotNull(estimatedPrescription.DoseAdjustmentCyclePhase);
            Assert.Equal(nameof(PhaseReviewProvenance.Estimated),
                estimatedPrescription.DoseAdjustmentPhaseProvenance);

            // The next day's check-in is not an input: ApplyAsync reads check-ins only on the current
            // day, so changing it must not rewrite that day.
            var nextDay = await seed.WorkoutCycleReadinessOccurrences.AsNoTracking()
                .SingleAsync(row => row.UserId == userId && row.LocalDate == today.AddDays(1));
            var nextDayCheckIn = await seed.DailyReadinessLogs.AsNoTracking()
                .SingleAsync(row => row.UserId == userId && row.Date == today.AddDays(1));
            nextDayCheckIn.PlanningRevision = 7;
            nextDayCheckIn.Energy = 1;
            await seed.SaveChangesAsync();
            await using var changed = new PostgresDbContext(
                new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);
            await new PostgresWorkoutPlanAndSessionStore(changed, clock).LoadOverviewAsync(userId,
                new WorkoutOverviewRequest(today));
            var nextDayAfter = await seed.WorkoutCycleReadinessOccurrences.AsNoTracking()
                .SingleAsync(row => row.UserId == userId && row.WorkoutDayId == nextDay.WorkoutDayId);
            Assert.Equal(nextDay.InputFingerprint, nextDayAfter.InputFingerprint);
            Assert.Equal(nextDay.UpdatedAtUtc, nextDayAfter.UpdatedAtUtc);

            // A second reconcile must rewrite nothing.
            await AssertSecondReadRewritesNothingAsync(connectionString, userId, today, clock);
        }
        finally
        {
            await CleanupAsync(connectionString, userId);
        }
    }

    /// <summary>
    ///     Compares a per-day prescription with the stored batched one member by member. The jsonb
    ///     column normalizes key order and spacing, so a raw text compare would report a storage
    ///     normalization as a behaviour difference; the values themselves are compared as parsed JSON.
    /// </summary>
    private static void AssertSamePrescription(string perDay, string batched, string day)
    {
        var expected = JsonNode.Parse(perDay)!.AsObject();
        var actual = JsonNode.Parse(batched)!.AsObject();
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (member, value) in expected)
        {
            Assert.True(actual.TryGetPropertyValue(member, out var other),
                $"The batched prescription for {day} lost the member {member}.");
            Assert.True(JsonNode.DeepEquals(value, other),
                $"The batched prescription for {day} changed {member}: {value?.ToJsonString()} to {other?.ToJsonString()}.");
        }
    }

    /// <summary>
    ///     Proves every member of the consumed record is load-bearing: replacing it with a distinct value must change
    ///     the hash. The cases are checked against the record's own properties, so a member added without a case
    ///     fails here instead of silently leaving the fingerprint incomplete.
    /// </summary>
    [Fact]
    public void FingerprintChangesForEachConsumedMember()
    {
        var record = new CycleReadinessConsumedInputs(new DateOnly(2026, 6, 1), "UTC", "policy-1",
            new PlannedPrescriptionSnapshot(Guid.Empty, "synthetic", nameof(WorkoutType.Rest), null, null, []),
            new CycleReadinessCheckInInputs(new DateOnly(2026, 6, 1), "UTC",
                new DateTime(2026, 6, 1, 7, 0, 0, DateTimeKind.Utc), 3, 2, 2, 2, 1, 7.5m),
            new CycleReadinessPhaseInputs(Guid.Empty, new DateOnly(2026, 6, 1), nameof(CyclePhase.Follicular)),
            new DateOnly(2026, 7, 1), [new DateOnly(2026, 5, 4), new DateOnly(2026, 6, 1)],
            "{\"Pregnancy\":1,\"Contraception\":1}",
            [new CycleSafetySymptom(new DateOnly(2026, 6, 2), "Cramps", 4)], 5, new DateOnly(2026, 6, 3), true);
        var baseline = PostgresCycleReadinessReconciler.BuildInputFingerprint(record);
        var changed = new (string Member, CycleReadinessConsumedInputs Value)[]
        {
            (nameof(record.TargetDate), record with { TargetDate = record.TargetDate.AddDays(1) }),
            (nameof(record.ZoneId), record with { ZoneId = "Europe/Berlin" }),
            (nameof(record.PolicyVersion), record with { PolicyVersion = "policy-2" }),
            (nameof(record.Baseline), record with
            {
                Baseline = record.Baseline with { Name = "synthetic changed" }
            }),
            (nameof(record.CheckIn), record with
            {
                CheckIn = record.CheckIn! with { Revision = record.CheckIn!.Revision + 1 }
            }),
            (nameof(record.Phase), record with
            {
                Phase = record.Phase! with { Phase = nameof(CyclePhase.Luteal) }
            }),
            (nameof(record.EstimatedLatestEndDate), record with
            {
                EstimatedLatestEndDate = record.EstimatedLatestEndDate!.Value.AddDays(1)
            }),
            (nameof(record.EstimatedCycleStarts), record with
            {
                EstimatedCycleStarts = [.. record.EstimatedCycleStarts, new DateOnly(2026, 6, 29)]
            }),
            (nameof(record.ReproductiveContextJson), record with { ReproductiveContextJson = "{\"Pregnancy\":2}" }),
            (nameof(record.Symptoms), record with
            {
                Symptoms = [.. record.Symptoms, new CycleSafetySymptom(new DateOnly(2026, 6, 3), "Cramps", 5)]
            }),
            (nameof(record.PreviousPain), record with { PreviousPain = 4 }),
            (nameof(record.ChangedPainDate), record with { ChangedPainDate = record.ChangedPainDate!.Value.AddDays(1) }),
            (nameof(record.InjurySafetyConcern), record with { InjurySafetyConcern = false })
        };
        // One case per member the record declares: a member added without a case fails here.
        Assert.Equal(typeof(CycleReadinessConsumedInputs).GetProperties().Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal),
            changed.Select(item => item.Member).OrderBy(name => name, StringComparer.Ordinal));
        foreach (var (member, value) in changed)
            Assert.True(baseline != PostgresCycleReadinessReconciler.BuildInputFingerprint(value),
                $"The {member} member is not hashed.");
    }

    /// <summary>
    ///     Proves the stored fingerprint changes exactly when a day's prescription can change, by editing real
    ///     rows — through their stores where one can express the edit, directly where none can — and reloading
    ///     the overview. The production gate owns the decision, so this test never re-implements it: it names the
    ///     days that must change and the days that must not.
    /// </summary>
    [PostgresFact]
    public async Task FingerprintTracksExactlyTheInputsADayConsumed()
    {
        var connectionString = RequireSyntheticConnection();

        // A pinned clock: the test's day and every production sample agree for the whole run, so a
        // UTC-midnight crossing mid-test cannot flip a day from eligible to ineligible.
        var nowUtc = DateTime.UtcNow;
        var clock = new FixedClock(new DateTimeOffset(nowUtc, TimeSpan.Zero));
        var today = DateOnly.FromDateTime(nowUtc);
        var userId = Guid.CreateVersion7();
        await using var seed = new PostgresDbContext(
            new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);
        try
        {
            var account = await SeedReadinessAccountAsync(seed, userId, today, nowUtc,
                seedLosingCheckIn: false);
            var history = new PostgresCycleHistoryStore(seed, clock);
            var checkIns = new PostgresCheckInAndInjuryStore(seed, clock);
            await ReloadAsync(connectionString, userId, today, clock);
            var before = await SnapshotAsync(connectionString, userId);
            Assert.Equal(PlannedDays, before.Count);

            // A symptom inside the day's window is an input of every eligible day, so every day rewrites.
            await history.SaveSymptomAsync(new SaveCycleSymptom(userId, account.InsideSymptomId,
                account.LatestCycleId, today.AddDays(-2), "Cramps", 5, null), CancellationToken.None);
            await ReloadAsync(connectionString, userId, today, clock);
            var afterInside = await SnapshotAsync(connectionString, userId);
            AssertFingerprintChanged(before, afterInside, account.DayIds, "in-window symptom edit");
            before = afterInside;

            // A symptom outside every window is not an input, so no day rewrites.
            await history.SaveSymptomAsync(new SaveCycleSymptom(userId, account.OutsideSymptomId,
                account.OutsideCycleId, today.AddDays(-200), "Cramps", 6, null), CancellationToken.None);
            await ReloadAsync(connectionString, userId, today, clock);
            var afterOutside = await SnapshotAsync(connectionString, userId);
            AssertFingerprintUnchanged(before, afterOutside, account.DayIds, "out-of-window symptom edit");
            before = afterOutside;

            // The next day's check-in is read only on that day, so no day rewrites.
            await checkIns.SaveCheckInAsync(new SaveDailyCheckInRequest(userId, account.NextDayCheckInId,
                today.AddDays(1), null, null, 1, null, null, null, 1, null, PlanningSleepQuality: 1,
                PlanningStress: 1, PlanningTimeZoneId: "UTC"), CancellationToken.None);
            await ReloadAsync(connectionString, userId, today, clock);
            var afterNextDay = await SnapshotAsync(connectionString, userId);
            AssertFingerprintUnchanged(before, afterNextDay, account.DayIds, "next-day check-in edit");
            before = afterNextDay;

            // A closed cycle older than the four starts the estimate reads covers no eligible day, so
            // editing its dates rewrites nothing.
            await history.SaveCycleAsync(new SaveCycleObservation(userId, account.OutsideCycleId,
                today.AddDays(-229), today.AddDays(-197)), CancellationToken.None);
            await ReloadAsync(connectionString, userId, today, clock);
            var afterUncovered = await SnapshotAsync(connectionString, userId);
            AssertFingerprintUnchanged(before, afterUncovered, account.DayIds, "uncovered closed-cycle edit");
            before = afterUncovered;

            // A start the estimate agreed on is an input of every estimated day; the current day's
            // confirmed phase never reads it, so only the days without a phase log rewrite.
            await history.SaveCycleAsync(new SaveCycleObservation(userId, account.ClosedCycleId,
                today.AddDays(-30), today.AddDays(-12)), CancellationToken.None);
            var movedAnchor = await seed.CyclePhaseLogs.SingleAsync(row => row.UserId == userId &&
                row.CycleLogId == account.ClosedCycleId && row.LocalDate == today.AddDays(-31));
            movedAnchor.LocalDate = today.AddDays(-30);
            await seed.SaveChangesAsync();
            await ReloadAsync(connectionString, userId, today, clock);
            var afterEstimate = await SnapshotAsync(connectionString, userId);
            AssertFingerprintUnchanged(before, afterEstimate, new[] { account.DayIds[0] }, "estimated-start edit");
            AssertFingerprintChanged(before, afterEstimate, account.DayIds.Skip(1), "estimated-start edit");
            before = afterEstimate;

            // The current day's check-in content is an input only of that day, so only today rewrites.
            await checkIns.SaveCheckInAsync(new SaveDailyCheckInRequest(userId, account.WinningCheckInId,
                today, null, null, 2, null, null, null, 2, null, PlanningSleepQuality: 2,
                PlanningStress: 1, PlanningTimeZoneId: "UTC"), CancellationToken.None);
            await ReloadAsync(connectionString, userId, today, clock);
            var afterWinning = await SnapshotAsync(connectionString, userId);
            AssertFingerprintChanged(before, afterWinning, new[] { account.DayIds[0] }, "winning check-in edit");
            AssertFingerprintUnchanged(before, afterWinning, account.DayIds.Skip(1), "winning check-in edit");
            before = afterWinning;

            // The latest recorded pain before the day sits inside every day's window, so raising it
            // rewrites every day.
            var previousPain = await seed.DailyReadinessLogs.SingleAsync(row => row.UserId == userId &&
                row.Date == today.AddDays(-2));
            previousPain.Pain = 5;
            await seed.SaveChangesAsync();
            await ReloadAsync(connectionString, userId, today, clock);
            var afterPreviousPain = await SnapshotAsync(connectionString, userId);
            AssertFingerprintChanged(before, afterPreviousPain, account.DayIds, "previous-pain edit");
            before = afterPreviousPain;

            // Today's phase log is read only on the current day: the estimate reads recorded starts, not
            // phase logs, so no later day rewrites.
            var phaseLog = await seed.CyclePhaseLogs.SingleAsync(row => row.UserId == userId &&
                row.LocalDate == today && row.Phase == "Follicular");
            phaseLog.Phase = nameof(CyclePhase.Luteal);
            await seed.SaveChangesAsync();
            await ReloadAsync(connectionString, userId, today, clock);
            var afterPhase = await SnapshotAsync(connectionString, userId);
            AssertFingerprintChanged(before, afterPhase, new[] { account.DayIds[0] }, "phase-log edit");
            AssertFingerprintUnchanged(before, afterPhase, account.DayIds.Skip(1), "phase-log edit");
            before = afterPhase;

            // A new pain answer on a day the day-level gate does not read still moves the review date,
            // which every day consumes, so every day rewrites.
            await checkIns.SaveCheckInAsync(new SaveDailyCheckInRequest(userId, account.NextDayCheckInId,
                today.AddDays(1), null, null, 1, 4, null, null, 1, null, PlanningSleepQuality: 1,
                PlanningStress: 1, PlanningTimeZoneId: "UTC", PlanningFatigue: 1),
                CancellationToken.None);
            await ReloadAsync(connectionString, userId, today, clock);
            var afterPainReview = await SnapshotAsync(connectionString, userId);
            AssertFingerprintChanged(before, afterPainReview, account.DayIds, "pain-review date edit");
            before = afterPainReview;

            // An injury answer that withholds training is the same safety answer for every day. The row is
            // written directly because the injury store also suppresses exercises and flags a safety
            // regeneration, which would change the eligible day set rather than only this input.
            seed.WorkoutInjuryLogs.Add(new WorkoutInjuryLogRecord
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                SiteFlag = 1,
                Status = "Acute",
                Since = today.AddDays(-5),
                Pain = 4,
                WorseningTrigger = nameof(InjuryWorseningTrigger.DeepKneeFlexion),
                Date = today,
                CreatedAt = nowUtc
            });
            await seed.SaveChangesAsync();
            await ReloadAsync(connectionString, userId, today, clock);
            var afterInjury = await SnapshotAsync(connectionString, userId);
            AssertFingerprintChanged(before, afterInjury, account.DayIds, "injury safety edit");
            before = afterInjury;

            // The consent and the estimate's inputs are read only on days whose phase survived the day-level
            // gate, so only those days may rewrite. The oracle answers which days those are: ApplyAsync
            // returns the consent it read, and it is null exactly when no phase survived.
            var dayRows = await seed.WorkoutDays.AsNoTracking().Where(row => row.UserId == userId).ToListAsync();
            var baselines = BaselinesFor(dayRows, await seed.WorkoutDayExercises.AsNoTracking()
                .Where(row => row.UserId == userId).ToListAsync());
            var phaseDays = new List<Guid>();
            var noPhaseDays = new List<Guid>();
            foreach (var dayRow in dayRows)
            {
                var probe = await PostgresCycleReadinessPrescription.ApplyAsync(seed, userId, dayRow.Date!.Value,
                    "UTC", clock.GetUtcNow(), baselines[dayRow.Id], CancellationToken.None);
                (probe.Inputs.ReproductiveContextJson is null ? noPhaseDays : phaseDays).Add(dayRow.Id);
            }
            output.WriteLine($"phase days={phaseDays.Count} no-phase days={noPhaseDays.Count}");
            Assert.NotEmpty(phaseDays);
            Assert.NotEmpty(noPhaseDays);

            // The consent gates the confirmed day's phase and the estimate, so every day that consumed a
            // phase rewrites: the current day loses its confirmed phase and the estimated days lose theirs.
            // The change goes through the real profile store, exactly as the app writes it, and a fresh context
            // proves the stored column itself changed before the overview read is compared.
            var profileStore = new PostgresProfileDataStore(seed, clock);
            var loadedProfile = await profileStore.LoadAsync(userId, CancellationToken.None);
            Assert.NotNull(loadedProfile);
            var consentJson = ReproductiveContextCodec.Serialize(new ReproductiveContext(
                PregnancyStatus.No, ContraceptionStatus.HormonalContraception));
            var consentResult = await profileStore.UpdateProfileAsync(new UpdateServerProfileRequest(userId,
                loadedProfile.Version, null, null, false, null, null, null, null, null, null, null, null,
                ReproductiveContextJson: consentJson), CancellationToken.None);
            Assert.Equal(ServerProfileWriteStatus.Saved, consentResult.Status);
            await using (var fresh = new PostgresDbContext(
                new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options))
            {
                await SyntheticTenantSession.SetAsync(fresh, userId);
                var storedConsent = await fresh.UserProfiles.AsNoTracking().Where(row => row.UserId == userId)
                    .Select(row => row.ReproductiveContextJson).SingleAsync();
                // jsonb re-serializes the stored JSON with spaces, so the value is compared, not its text.
                Assert.Equal(ReproductiveContextCodec.Parse(consentJson),
                    ReproductiveContextCodec.Parse(storedConsent));
            }
            await ReloadAsync(connectionString, userId, today, clock);
            var afterConsent = await SnapshotAsync(connectionString, userId);
            AssertFingerprintChanged(before, afterConsent, phaseDays, "profile consent edit");
            AssertFingerprintUnchanged(before, afterConsent, noPhaseDays, "profile consent edit");
            before = afterConsent;

            // A planned baseline is an input of its own day only.
            var lastDayId = account.DayIds[^1];
            var baselineDay = await seed.WorkoutDays.SingleAsync(row => row.Id == lastDayId);
            baselineDay.PlannedActivityPrescriptionJson = "{\"synthetic\":\"baseline edit\"}";
            await seed.SaveChangesAsync();
            await ReloadAsync(connectionString, userId, today, clock);
            var afterBaseline = await SnapshotAsync(connectionString, userId);
            AssertFingerprintChanged(before, afterBaseline, new[] { lastDayId }, "baseline edit");
            AssertFingerprintUnchanged(before, afterBaseline, account.DayIds.SkipLast(1), "baseline edit");
            before = afterBaseline;

            // Moving the menstrual anchor off the covering cycle's start date removes the anchor the current
            // day consumes and disables the estimate for later days, so every day with a phase rewrites.
            var anchorLog = await seed.CyclePhaseLogs.SingleAsync(row => row.UserId == userId &&
                row.CycleLogId == account.LatestCycleId && row.Phase == "Menstrual");
            anchorLog.LocalDate = anchorLog.LocalDate.AddDays(1);
            await seed.SaveChangesAsync();
            await ReloadAsync(connectionString, userId, today, clock);
            var afterAnchor = await SnapshotAsync(connectionString, userId);
            AssertFingerprintChanged(before, afterAnchor, phaseDays, "covered-cycle anchor edit");
            AssertFingerprintUnchanged(before, afterAnchor, noPhaseDays, "covered-cycle anchor edit");
        }
        finally
        {
            await CleanupAsync(connectionString, userId);
        }
    }

    /// <summary>
    ///     Seeds one synthetic account: an active plan, a consenting profile, four anchored recorded starts
    ///     the estimate agrees on, an older closed cycle no estimated day reads, two check-ins on the
    ///     current day, symptoms inside and outside every pattern window, and
    ///     <see cref="PlannedDays"/> planned days starting today.
    /// </summary>
    private static async Task<SyntheticAccount> SeedReadinessAccountAsync(PostgresDbContext seed,
        Guid userId, DateOnly today, DateTime nowUtc, bool seedLosingCheckIn = true)
    {
        seed.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"readiness-{userId:N}@example.invalid",
            Username = $"readiness_{userId:N}"[..24],
            CredentialType = "Password",
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc,
            IsOnboardingComplete = true
        });
        await seed.SaveChangesAsync();
        await SyntheticTenantSession.SetAsync(seed, userId);
        seed.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TimeZoneId = "UTC"
        });
        // The estimate and every estimated day need the consent that allows a cycle-phase adjustment;
        // without this profile the phase is dropped before the estimate can answer.
        seed.UserProfiles.Add(new UserProfileRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = "Synthetic readiness profile",
            // A supported adult birth date: without one the store's population-safety rule treats a
            // reproductive-context update as a safety event and removes every future day, leaving the
            // reconciler no eligible day on which the consent could be observed.
            DateOfBirth = new DateOnly(1992, 5, 20),
            ReproductiveContextJson = ReproductiveContextCodec.Serialize(
                new ReproductiveContext(PregnancyStatus.No, ContraceptionStatus.No)),
            UpdatedAt = nowUtc
        });
        var planId = Guid.CreateVersion7();
        seed.WorkoutPlans.Add(new WorkoutPlanRecord
        {
            Id = planId,
            UserId = userId,
            Name = "Synthetic readiness plan",
            IsActive = true,
            CyclePhaseTarget = "Follicular",
            CreatedAt = nowUtc
        });

        // The estimate answers only when the four recorded starts agree on a phase, so the fixture uses
        // four equal 28-day intervals: every future day has an estimated phase, not just the first ten.
        // The newest cycle is open and covers this week, and every start carries a menstrual anchor on
        // its first day. Each length is the one the cycle store recomputes, so a cycle edit cannot
        // rewrite a day through a derived length.
        var latestCycleId = Guid.CreateVersion7();
        var closedCycleIds = new[] { Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7() };
        var closedStarts = new[] { today.AddDays(-31), today.AddDays(-59), today.AddDays(-87) };
        seed.CycleLogs.Add(new CycleLogRecord
        {
            Id = latestCycleId,
            UserId = userId,
            StartDate = today.AddDays(-3),
            CycleLength = 0,
            CreatedAt = nowUtc
        });
        seed.CyclePhaseLogs.Add(Phase(userId, latestCycleId, "Menstrual", today.AddDays(-3),
            nowUtc.AddDays(-3)));
        for (var index = 0; index < closedCycleIds.Length; index++)
        {
            seed.CycleLogs.Add(new CycleLogRecord
            {
                Id = closedCycleIds[index],
                UserId = userId,
                StartDate = closedStarts[index],
                EndDate = index == 0 ? today.AddDays(-12) : closedStarts[index - 1].AddDays(-12),
                CycleLength = 28,
                CreatedAt = nowUtc
            });
            seed.CyclePhaseLogs.Add(Phase(userId, closedCycleIds[index], "Menstrual", closedStarts[index],
                nowUtc.AddDays(-1)));
        }
        // A fifth closed cycle covers the symptom outside every pattern window. It is older than the four
        // starts the estimate reads, so editing its dates cannot change an estimated day.
        var outsideCycleId = Guid.CreateVersion7();
        seed.CycleLogs.Add(new CycleLogRecord
        {
            Id = outsideCycleId,
            UserId = userId,
            StartDate = today.AddDays(-230),
            EndDate = today.AddDays(-199),
            CycleLength = 143,
            CreatedAt = nowUtc
        });
        seed.CyclePhaseLogs.AddRange(
            Phase(userId, latestCycleId, "Follicular", today, nowUtc.AddHours(-1)),
            // A phase log on a day its cycle never covers, which the day-level gate must ignore.
            Phase(userId, closedCycleIds[0], "Luteal", today.AddDays(1), nowUtc.AddHours(-1)));

        var winningCheckInId = Guid.CreateVersion7();
        var nextDayCheckInId = Guid.CreateVersion7();
        var checkIns = new List<DailyReadinessLogRecord>
        {
            CheckIn(userId, today, 1, 5, 5, 1, 85, nowUtc, tier: ReadinessTier.High, id: winningCheckInId),
            CheckIn(userId, today.AddDays(1), 1, 5, 5, 1, 85, nowUtc, tier: ReadinessTier.High,
                id: nextDayCheckInId),
            // Prior pain inside today's window and outside it.
            CheckIn(userId, today.AddDays(-2), 1, null, null, null, null, nowUtc, pain: 4),
            CheckIn(userId, today.AddDays(-13), 1, null, null, null, null, nowUtc, pain: 2),
            CheckIn(userId, today.AddDays(-30), 1, null, null, null, null, nowUtc, pain: 1)
        };
        if (seedLosingCheckIn)
            // Two check-ins on one date, where the higher PlanningRevision must shape the day. Only the
            // equivalence oracle seeds this state: the check-in store refuses a second row per date, so a
            // test that edits a check-in cannot start from it.
            checkIns.Insert(0, CheckIn(userId, today, 2, 3, 5, 5, 30, nowUtc, tier: ReadinessTier.Low));
        seed.DailyReadinessLogs.AddRange(checkIns);

        var insideSymptomId = Guid.CreateVersion7();
        var outsideSymptomId = Guid.CreateVersion7();
        seed.SymptomLogs.AddRange(
            Symptom(userId, today.AddDays(-2), latestCycleId, 4, nowUtc, insideSymptomId),
            Symptom(userId, today.AddDays(-13), latestCycleId, 3, nowUtc),
            Symptom(userId, today.AddDays(-200), outsideCycleId, 5, nowUtc, outsideSymptomId));

        // One legacy catalog row satisfies the day-exercise foreign key; the schema fixture seeds the catalog.
        var accessoryExerciseId = await seed.Exercises.AsNoTracking().OrderBy(exercise => exercise.Id)
            .Select(exercise => exercise.Id).FirstAsync();
        var dayIds = new Guid[PlannedDays];
        for (var index = 0; index < PlannedDays; index++)
        {
            var date = today.AddDays(index);
            dayIds[index] = Guid.CreateVersion7();
            seed.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = dayIds[index],
                UserId = userId,
                WorkoutPlanId = planId,
                Date = date,
                DayOfWeek = (int)date.DayOfWeek,
                WorkoutType = "Strength",
                ActivityTypeId = (int)WorkoutActivityType.GeneralStrength,
                Name = $"Synthetic readiness day {index + 1}"
            });
            // An optional accessory slot the tier rule can reduce, so the low check-in has a set to remove.
            seed.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                WorkoutDayId = dayIds[index],
                ExerciseId = accessoryExerciseId,
                PlanningSlotId = $"synthetic-accessory-{index + 1}",
                Sets = AccessoryWorkingSets,
                OptionalSets = AccessoryOptionalSets,
                Reps = 8,
                IsOptional = true
            });
        }

        await seed.SaveChangesAsync();
        return new SyntheticAccount(latestCycleId, closedCycleIds[0], outsideCycleId, insideSymptomId,
            outsideSymptomId, winningCheckInId, nextDayCheckInId, dayIds);
    }

    /// <summary>The disposable database this class writes to, refused unless it is a loopback synthetic one.</summary>
    private static string RequireSyntheticConnection() =>
        TestPostgresConnection.Require(SyntheticDatabasePrefix, TestPostgresConnection.WriteVariable);

    /// <summary>Deletes the synthetic account this class created, leaving the database as it was.</summary>
    private static async Task CleanupAsync(string connectionString, Guid userId)
    {
        await using var cleanup = new PostgresDbContext(
            new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);
        await cleanup.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        NpgsqlConnection.ClearAllPools();
    }

    /// <summary>The planned snapshot each day starts from, with the exercises the day actually holds.</summary>
    private static Dictionary<Guid, PlannedPrescriptionSnapshot> BaselinesFor(
        IReadOnlyList<WorkoutDayRecord> days, IReadOnlyList<WorkoutDayExerciseRecord> exercises) =>
        days.ToDictionary(day => day.Id, day => new PlannedPrescriptionSnapshot(day.Id, day.Name, day.WorkoutType,
            day.ActivityTypeId, day.PlannedMainDurationMinutes,
            exercises.Where(row => row.WorkoutDayId == day.Id).Select(PlannedExerciseSnapshot.FromRecord).ToArray())
        {
            ActivityPrescriptionJson = day.PlannedActivityPrescriptionJson
        });

    private sealed record SyntheticAccount(Guid LatestCycleId, Guid ClosedCycleId, Guid OutsideCycleId,
        Guid InsideSymptomId, Guid OutsideSymptomId, Guid WinningCheckInId, Guid NextDayCheckInId,
        Guid[] DayIds);

    private sealed record StoredOccurrence(string Fingerprint, string Prescription, DateTime UpdatedAtUtc);

    private static async Task ReloadAsync(string connectionString, Guid userId, DateOnly today,
        TimeProvider clock)
    {
        await using var database = new PostgresDbContext(
            new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);
        await new PostgresWorkoutPlanAndSessionStore(database, clock).LoadOverviewAsync(userId,
            new WorkoutOverviewRequest(today));
    }

    private static async Task<Dictionary<Guid, StoredOccurrence>> SnapshotAsync(string connectionString,
        Guid userId)
    {
        await using var database = new PostgresDbContext(
            new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);
        await SyntheticTenantSession.SetAsync(database, userId);
        return await database.WorkoutCycleReadinessOccurrences.AsNoTracking().Where(row => row.UserId == userId)
            .ToDictionaryAsync(row => row.WorkoutDayId,
                row => new StoredOccurrence(row.InputFingerprint, row.PrescriptionJson, row.UpdatedAtUtc));
    }

    /// <summary>
    ///     Reads the overview twice and proves the second read rewrote nothing: a batched read that took the wrong
    ///     window or hashed a different member set would move a stored occurrence on the second run.
    /// </summary>
    private static async Task AssertSecondReadRewritesNothingAsync(string connectionString, Guid userId,
        DateOnly today, TimeProvider clock)
    {
        var before = await SnapshotAsync(connectionString, userId);
        await ReloadAsync(connectionString, userId, today, clock);
        var after = await SnapshotAsync(connectionString, userId);
        Assert.Equal(before.Count, after.Count);
        foreach (var (dayId, snapshot) in before)
            Assert.True(snapshot == after[dayId], $"The second overview read rewrote day {dayId}.");
    }

    /// <summary>
    ///     Asserts the fingerprint itself changed, not merely that the row was rewritten: a rewrite caused by
    ///     an input the fingerprint omits would pass a whole-row compare but fails here.
    /// </summary>
    private static void AssertFingerprintChanged(IReadOnlyDictionary<Guid, StoredOccurrence> before,
        IReadOnlyDictionary<Guid, StoredOccurrence> after, IEnumerable<Guid> dayIds, string change)
    {
        foreach (var dayId in dayIds)
        {
            Assert.True(before[dayId].Fingerprint != after[dayId].Fingerprint,
                $"The {change} did not change the fingerprint of day {dayId}.");
        }
    }

    private static void AssertFingerprintUnchanged(IReadOnlyDictionary<Guid, StoredOccurrence> before,
        IReadOnlyDictionary<Guid, StoredOccurrence> after, IEnumerable<Guid> dayIds, string change)
    {
        foreach (var dayId in dayIds)
        {
            Assert.True(before[dayId] == after[dayId],
                $"The {change} changed the fingerprint of day {dayId}.");
        }
    }

    private static CyclePhaseLogRecord Phase(Guid userId, Guid cycleId, string phase, DateOnly localDate,
        DateTime loggedAt) => new()
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            CycleLogId = cycleId,
            Phase = phase,
            LocalDate = localDate,
            LoggedAt = loggedAt,
            CreatedAt = loggedAt
        };

    private static SymptomLogRecord Symptom(Guid userId, DateOnly date, Guid cycleId, int severity,
        DateTime createdAt, Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(),
        UserId = userId,
        CycleLogId = cycleId,
        Date = date,
        SymptomType = "Cramps",
        Severity = severity,
        CreatedAt = createdAt
    };

    private static DailyReadinessLogRecord CheckIn(Guid userId, DateOnly date, long revision,
        int? sleepQuality, int? fatigue, int? stress, int? score, DateTime recordedAtUtc,
        int? pain = null, ReadinessTier? tier = null, Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(),
        UserId = userId,
        Date = date,
        Pain = pain,
        PlanningSleepQuality = sleepQuality,
        PlanningFatigue = fatigue,
        // The day-level gate scores energy, not the legacy fatigue field; a zero energy is InvalidInput
        // and would make today's check-in unscorable, hiding the winning-row input from the fixture.
        Energy = fatigue,
        PlanningStress = stress,
        PlanningTimeZoneId = "UTC",
        PlanningRecordedAtUtc = recordedAtUtc,
        PlanningRevision = revision,
        ReadinessScore = score ?? 0,
        ReadinessTier = tier ?? default,
        Phase = "Unknown",
        CreatedAt = recordedAtUtc
    };

    /// <summary>Counts the statements a read issues and groups them by the table they name.</summary>
    private sealed class CommandCounter : DbCommandInterceptor
    {
        private readonly List<string> _commands = [];

        public int Commands
        {
            get { lock (_commands) return _commands.Count; }
        }

        public int CountFor(string table)
        {
            lock (_commands) return _commands.Count(command => command.Contains(table, StringComparison.Ordinal));
        }

        public string[] ForTable(string table)
        {
            lock (_commands) return _commands.Where(command => command.Contains(table, StringComparison.Ordinal)).ToArray();
        }

        public IReadOnlyDictionary<string, int> Tables()
        {
            string[] names =
            [
                "user_profiles", "workout_injury_logs", "workout_plan_revisions_v02",
                "workout_account_planning_states", "daily_readiness_logs", "cycle_phase_logs",
                "cycle_logs", "symptom_logs", "workout_session_logs", "workout_days",
                "workout_day_exercises", "workout_cycle_readiness_occurrences", "workout_completion_day_credits",
                "food_item_entries", "daily_nutrition_logs", "logged_meals", "logged_meal_entries",
                "catalog_food_items", "user_food_items", "catalog.exercises", "workout_exercise_definitions"
            ];
            lock (_commands)
                return names.Where(name => _commands.Any(command => command.Contains(name, StringComparison.Ordinal)))
                    .ToDictionary(name => name,
                        name => _commands.Count(command => command.Contains(name, StringComparison.Ordinal)));
        }

        private void Record(DbCommand command)
        {
            lock (_commands) _commands.Add(command.CommandText);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command,
            CommandEventData eventData, InterceptionResult<object> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }
    }
}
