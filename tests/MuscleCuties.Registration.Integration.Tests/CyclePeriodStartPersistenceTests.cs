using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.CheckInAndInjury;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.History;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.PhaseLog;
using MuscleCuties.Infrastructure.PostgreSql.Dashboard;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Targets;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.CheckInAndInjury;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.History;
using MuscleCuties.UseCases.Features.Cycle.PhaseLog;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>A logged flow keeps the running cycle; only a stated period start opens the next one.</summary>
public sealed class CyclePeriodStartPersistenceTests
{
    private const int Length = 28;
    private static readonly DateOnly Start = new(2026, 11, 2);

    [PostgresFact]
    public Task FlowOnDayTwoKeepsOneOpenCycle() => WithStartedCycleAsync(async rig =>
    {
        await rig.SaveAsync(2, CyclePhaseDto.Menstrual, isPeriodStart: false);
        await AssertOneOpenCycleAsync(rig, 2, "Menstrual");
    });

    [PostgresFact]
    public Task MidCycleFlowWithTheOvulatoryPhaseKeepsOneOpenCycle() => WithStartedCycleAsync(async rig =>
    {
        await rig.SaveAsync(15, CyclePhaseDto.Ovulatory, isPeriodStart: false);
        await AssertOneOpenCycleAsync(rig, 15, "Ovulatory");
    });

    [PostgresFact]
    public Task AnOlderClientWithoutTheFieldKeepsOneCycleOnDayTwoAndOnReplay() => WithStartedCycleAsync(async rig =>
    {
        // The older client sent the start note with every flow, so its note is not kept as a start mark.
        await rig.SaveAsync(2, CyclePhaseDto.Menstrual, isPeriodStart: null, note: "Period started");
        await rig.SaveAsync(2, CyclePhaseDto.Menstrual, isPeriodStart: null, note: "Period started");
        await AssertOneOpenCycleAsync(rig, 2, "Menstrual");
        Assert.Null((await rig.LogAsync(2)).Note);
    });

    [PostgresTheory]
    [InlineData(5)]
    [InlineData(15)]
    public Task AnExplicitStartClosesTheCycleAndOpensTheNext(int cycleDay) => WithStartedCycleAsync(async rig =>
    {
        await rig.SaveAsync(cycleDay, CyclePhaseDto.Menstrual, isPeriodStart: true, note: "Period started");

        var date = Start.AddDays(cycleDay - 1);
        var cycles = await rig.CyclesAsync();
        Assert.Equal(2, cycles.Count);
        Assert.Equal((Start, (DateOnly?)date, cycleDay - 1), (cycles[0].StartDate, cycles[0].EndDate, cycles[0].CycleLength));
        Assert.Equal((date, (DateOnly?)null, 0), (cycles[1].StartDate, cycles[1].EndDate, cycles[1].CycleLength));
        Assert.Equal((cycles[1].Id, "Period started"), ((await rig.LogAsync(cycleDay)).CycleLogId!.Value, (await rig.LogAsync(cycleDay)).Note));
    });

    [PostgresFact]
    public Task AMenstrualLogAfterDayTenStillOpensACycle() => WithStartedCycleAsync(async rig =>
    {
        await rig.SaveAsync(11, CyclePhaseDto.Menstrual, isPeriodStart: null);
        Assert.Equal(2, (await rig.CyclesAsync()).Count);
    });

    [PostgresFact]
    public async Task FlowOnEveryPeriodDayGivesTheEstimatesOfTheFirstDayAlone()
    {
        var expected = new List<string>();
        await WithStartedCycleAsync(async rig => expected = await rig.EstimatesAsync());
        await WithStartedCycleAsync(async rig =>
        {
            for (var day = 2; day <= 5; day++)
                await rig.SaveAsync(day, CyclePhaseDto.Menstrual, isPeriodStart: false);
            Assert.Equal(expected, await rig.EstimatesAsync());
        });
    }

    [PostgresFact]
    public Task TheOverviewTodayAndTheCheckInAgreeOnTheLoggedPhase() => WithStartedCycleAsync(async rig =>
    {
        await rig.SaveAsync(5, CyclePhaseDto.Menstrual, isPeriodStart: false);
        await rig.SaveAsync(8, CyclePhaseDto.Menstrual, isPeriodStart: false);
        await rig.AssertPhaseEverywhereAsync(8, "Menstrual");
        await rig.AssertPhaseEverywhereAsync(9, "Follicular");
        await rig.AssertPhaseEverywhereAsync(13, "Ovulatory");
        await rig.AssertPhaseEverywhereAsync(20, "Luteal");
        // A phase she corrects still moves the later days.
        await rig.SaveAsync(10, CyclePhaseDto.Ovulatory, isPeriodStart: false);
        await rig.AssertPhaseEverywhereAsync(13, "Luteal");
    });

    // Offsets are days from sign-up: a follicular pick then a later period, the same day, and a menstrual pick
    // whose real start was earlier or a month later.
    [PostgresTheory]
    [InlineData(CyclePhaseDto.Follicular, -7, 20)]
    [InlineData(CyclePhaseDto.Follicular, -7, 0)]
    [InlineData(CyclePhaseDto.Menstrual, 0, -2)]
    [InlineData(CyclePhaseDto.Menstrual, 0, 28)]
    public Task TheFirstPeriodReplacesTheSignUpEstimate(CyclePhaseDto picked, int impliedOffset, int periodOffset) =>
        WithAccountAsync(async rig =>
        {
            await rig.SeedSignUpEstimateAsync(picked, impliedOffset);
            await rig.SaveAsync(1 + periodOffset, CyclePhaseDto.Menstrual, isPeriodStart: true, note: "Period started");

            var start = Start.AddDays(periodOffset);
            var cycle = Assert.Single(await rig.CyclesAsync());
            Assert.Equal((start, (DateOnly?)null, 0), (cycle.StartDate, cycle.EndDate, cycle.CycleLength));
            Assert.Equal(cycle.Id, (await rig.LogAsync(1)).CycleLogId);

            // The next real start is the first one that completes a cycle.
            await rig.SaveAsync(1 + periodOffset + Length, CyclePhaseDto.Menstrual, isPeriodStart: true);
            var cycles = await rig.CyclesAsync();
            Assert.Equal([Length, 0], cycles.Select(row => row.CycleLength));
        });

    private static async Task AssertOneOpenCycleAsync(Rig rig, int loggedDay, string phase)
    {
        var cycle = Assert.Single(await rig.CyclesAsync());
        Assert.Equal((Start, (DateOnly?)null, 0), (cycle.StartDate, cycle.EndDate, cycle.CycleLength));
        var log = await rig.LogAsync(loggedDay);
        Assert.Equal((cycle.Id, phase, "Medium"), (log.CycleLogId!.Value, log.Phase, log.FlowIntensity));
    }

    private static Task WithStartedCycleAsync(Func<Rig, Task> test) => WithAccountAsync(async rig =>
    {
        await rig.SaveAsync(1, CyclePhaseDto.Menstrual, isPeriodStart: true, note: "Period started");
        await test(rig);
    });

    private static async Task WithAccountAsync(Func<Rig, Task> test)
    {
        var connection = TestPostgresConnection.Require("mc_test_");
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);
        var userId = Guid.NewGuid();
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        await SyntheticTenantSession.SetAsync(db, userId);
        db.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"cycle-start-{userId:N}@example.invalid",
            Username = $"cs_{userId.ToString("N")[..10]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now
        });
        await db.SaveChangesAsync();
        db.UserProfiles.Add(new UserProfileRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = "Synthetic",
            CycleLength = Length,
            ReproductiveContextJson = ReproductiveContextCodec.Serialize(
                new ReproductiveContext(PregnancyStatus.No, ContraceptionStatus.No)),
            UpdatedAt = now
        });
        await db.SaveChangesAsync();
        try
        {
            var rig = new Rig(db, userId, new PostgresCyclePhaseLogStore(db, new FixedClock(now)));
            await test(rig);
        }
        finally
        {
            db.ChangeTracker.Clear();
            await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(userId);
        }
    }

    private sealed record Rig(PostgresDbContext Db, Guid UserId, PostgresCyclePhaseLogStore Store)
    {
        public async Task SaveAsync(int cycleDay, CyclePhaseDto phase, bool? isPeriodStart, string? note = null)
        {
            var result = await Store.UpsertAsync(new SaveCyclePhaseLogInput(UserId.ToString(), Start.AddDays(cycleDay - 1),
                phase, FlowIntensityDto.Medium, note, isPeriodStart), CancellationToken.None);
            Assert.Equal(SaveCyclePhaseLogOutcomeKind.Saved, result.Outcome);
        }

        /// <summary>The rows registration writes for the phase picked on the first day.</summary>
        public async Task SeedSignUpEstimateAsync(CyclePhaseDto phase, int impliedOffset)
        {
            var created = new DateTime(2026, 11, 2, 12, 0, 0, DateTimeKind.Utc);
            var cycle = new CycleLogRecord
            {
                Id = Guid.NewGuid(), UserId = UserId, StartDate = Start.AddDays(impliedOffset), CreatedAt = created
            };
            Db.CycleLogs.Add(cycle);
            Db.CyclePhaseLogs.Add(new CyclePhaseLogRecord
            {
                Id = Guid.NewGuid(), UserId = UserId, CycleLogId = cycle.Id, Phase = phase.ToString(), LocalDate = Start,
                LoggedAt = Start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), CreatedAt = created,
                Note = CyclePeriodStartRule.OnboardingNote
            });
            await Db.SaveChangesAsync();
        }

        /// <summary>The whole overview estimate of every day of the cycle.</summary>
        public async Task<List<string>> EstimatesAsync()
        {
            var overview = new CycleHistoryUseCase(new PostgresCycleHistoryStore(Db, TimeProvider.System));
            var days = new List<string>();
            for (var day = 5; day <= Length; day++)
                // The source only names whether the day itself has an entry, so it is not part of the estimate.
                days.Add((await overview.ProjectPredictionAsync(UserId, Start.AddDays(day - 1)) with
                { PredictionSource = string.Empty }).ToString());
            return days;
        }

        public async Task AssertPhaseEverywhereAsync(int cycleDay, string phase)
        {
            var date = Start.AddDays(cycleDay - 1);
            var overview = await new CycleHistoryUseCase(new PostgresCycleHistoryStore(Db, TimeProvider.System))
                .ProjectPredictionAsync(UserId, date);
            var dashboard = await new PostgresDashboardOverviewStore(Db, new PostgresNutritionTargetProjectionStore(Db),
                TimeProvider.System).LoadOverviewAsync(UserId, date, "UTC", CancellationToken.None);
            await new PostgresCheckInAndInjuryStore(Db, TimeProvider.System).SaveCheckInAsync(new SaveDailyCheckInRequest(
                UserId, Guid.NewGuid(), date, 8, null, 4, 0, false, null, null, null, PlanningTimeZoneId: "UTC"),
                CancellationToken.None);
            var checkIn = await Db.DailyReadinessLogs.AsNoTracking().Where(row => row.UserId == UserId && row.Date == date)
                .Select(row => row.Phase).SingleAsync();
            await Db.DailyReadinessLogs.Where(row => row.UserId == UserId).ExecuteDeleteAsync();
            Assert.Equal((cycleDay, phase, phase, phase), (cycleDay, overview.CurrentPhase, dashboard.CurrentPhase, checkIn));
        }

        public Task<List<CycleLogRecord>> CyclesAsync() => Db.CycleLogs.AsNoTracking()
            .Where(row => row.UserId == UserId).OrderBy(row => row.StartDate).ToListAsync();

        public Task<CyclePhaseLogRecord> LogAsync(int cycleDay)
        {
            var date = Start.AddDays(cycleDay - 1);
            return Db.CyclePhaseLogs.AsNoTracking().SingleAsync(row => row.UserId == UserId && row.LocalDate == date);
        }
    }
}
