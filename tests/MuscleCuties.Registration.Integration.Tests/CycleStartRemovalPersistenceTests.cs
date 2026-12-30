using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.History;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.Overview;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.PhaseLog;
using MuscleCuties.Infrastructure.PostgreSql.Dashboard;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Targets;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.History;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Cycle.PhaseLog;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>Taking back a mistaken period start restores the estimates and never loses a logged flow or symptom.</summary>
public sealed class CycleStartRemovalPersistenceTests
{
    private const int Length = 28;
    private static readonly DateOnly First = new(2026, 9, 7);

    [PostgresFact]
    public async Task RemovingTheOpenStartRestoresTheEstimatesAndKeepsFlowAndSymptoms()
    {
        var expected = new List<CyclePredictionProjection>();
        await WithAccountAsync(async rig =>
        {
            await rig.StartAsync(1);
            expected = await rig.EstimatesAsync(15, 40);
        });
        await WithAccountAsync(async rig =>
        {
            await rig.StartAsync(1);
            await rig.StartAsync(15);
            // The days after the mistaken start were logged as its period.
            await rig.FlowAsync(16, CyclePhaseDto.Menstrual);
            await rig.SymptomAsync(15);

            await rig.RemoveAsync(15);

            var cycle = Assert.Single(await rig.CyclesAsync());
            Assert.Equal((rig.Day(1), (DateOnly?)null, 0), (cycle.StartDate, cycle.EndDate, cycle.CycleLength));
            var log = await rig.LogAsync(15);
            Assert.Equal((cycle.Id, "Medium", null), (log!.CycleLogId!.Value, log.FlowIntensity, log.Note));
            Assert.Equal("Medium", (await rig.LogAsync(16))!.FlowIntensity);
            Assert.Equal(cycle.Id, Assert.Single(await rig.SymptomsAsync()).CycleLogId);
            Assert.Equal(expected, await rig.EstimatesAsync(15, 40));
            Assert.Equal("Ovulatory", (await rig.Db.UserProfiles.AsNoTracking().SingleAsync(row => row.UserId == rig.UserId)).CurrentCyclePhase);
        });
    }

    [PostgresFact]
    public Task RemovingAMiddleStartJoinsItsDaysToThePreviousCycle() => WithAccountAsync(async rig =>
    {
        await rig.StartAsync(1);
        await rig.StartAsync(20);
        await rig.StartAsync(30);
        await rig.RemoveAsync(20);

        var cycles = await rig.CyclesAsync();
        Assert.Equal([(rig.Day(1), (DateOnly?)rig.Day(30), 29), (rig.Day(30), null, 0)],
            cycles.Select(row => (row.StartDate, row.EndDate, row.CycleLength)));
        Assert.Equal(cycles[0].Id, (await rig.LogAsync(20))!.CycleLogId);
    });

    [PostgresFact]
    public Task RemovingTheFirstOfTwoStartsKeepsItsLogsAndLeavesTheNextCycleAlone() => WithAccountAsync(async rig =>
    {
        await rig.StartAsync(1);
        await rig.SymptomAsync(2);
        await rig.StartAsync(30);
        await rig.RemoveAsync(1);

        var cycle = Assert.Single(await rig.CyclesAsync());
        Assert.Equal((rig.Day(30), (DateOnly?)null, 0), (cycle.StartDate, cycle.EndDate, cycle.CycleLength));
        var overview = await rig.OverviewAsync(30);
        Assert.Equal([rig.Day(1), rig.Day(30)], overview.PhaseLogs.Select(log => DateOnly.FromDateTime(log.LoggedAt)));
        Assert.Equal(rig.Day(2), Assert.Single(overview.History.Symptoms).Date);
        Assert.False((await rig.OverviewAsync(10)).Prediction.HasActiveCycle);
    });

    [PostgresFact]
    public Task RemovingTheOnlyStartLeavesNoCycleAndEveryFlowAndSymptom() => WithAccountAsync(async rig =>
    {
        await rig.StartAsync(1);
        await rig.FlowAsync(2, CyclePhaseDto.Menstrual);
        await rig.SymptomAsync(2);
        await rig.RemoveAsync(1);
        await rig.RemoveAsync(1);

        var overview = await rig.OverviewAsync(3);
        Assert.Empty(overview.History.Cycles);
        Assert.Equal((false, 0, "Unknown"), (overview.Prediction.HasActiveCycle, overview.Prediction.CurrentDay, overview.Prediction.CurrentPhase));
        Assert.Equal(["Medium", "Medium"], overview.PhaseLogs.Select(log => log.FlowIntensityValue));
        Assert.All(overview.PhaseLogs, log => Assert.Null(log.Note));
        Assert.Single(overview.History.Symptoms);
        var today = await new PostgresDashboardOverviewStore(rig.Db, new PostgresNutritionTargetProjectionStore(rig.Db),
            TimeProvider.System).LoadOverviewAsync(rig.UserId, rig.Day(3), "UTC", CancellationToken.None);
        Assert.Equal(("Unknown", false), (today.CurrentPhase, today.HasActiveCycle));

        // The right start, one day later, takes back the days it covers.
        await rig.StartAsync(2);
        var cycle = Assert.Single(await rig.CyclesAsync());
        Assert.Equal(cycle.Id, Assert.Single(await rig.SymptomsAsync()).CycleLogId);
        await rig.RemoveAsync(2);
        Assert.Empty((await rig.OverviewAsync(3)).History.Cycles);
        Assert.Single((await rig.OverviewAsync(3)).History.Symptoms);
    });

    [PostgresFact]
    public Task AStartWithoutAFlowLeavesNoEntryBehind() => WithAccountAsync(async rig =>
    {
        await rig.StartAsync(1);
        await rig.StartAsync(15, flow: null);
        await rig.RemoveAsync(15);
        Assert.Null(await rig.LogAsync(15));
    });

    [PostgresFact]
    public Task APhaseSheCorrectedInTheRemovedCycleStays() => WithAccountAsync(async rig =>
    {
        await rig.StartAsync(1);
        await rig.StartAsync(15);
        await rig.FlowAsync(18, CyclePhaseDto.Ovulatory);
        await rig.RemoveAsync(15);
        Assert.Equal("Ovulatory", (await rig.LogAsync(18))!.Phase);
    });

    [PostgresTheory]
    [InlineData(29)]
    [InlineData(27)]
    public async Task ACorrectedStartTakesItsBleedingDaysBack(int right)
    {
        var expected = new List<CyclePredictionProjection>();
        await WithAccountAsync(async rig =>
        {
            await rig.StartAsync(1);
            await rig.StartAsync(right);
            expected = await rig.EstimatesAsync(right, 60);
        });
        await WithAccountAsync(async rig =>
        {
            await rig.StartAsync(1);
            await rig.StartAsync(29);
            await rig.FlowAsync(30, CyclePhaseDto.Menstrual);
            await rig.FlowAsync(31, CyclePhaseDto.Menstrual);
            await rig.SymptomAsync(31);
            await rig.RemoveAsync(29);

            await rig.StartAsync(right);

            var cycle = (await rig.CyclesAsync())[^1];
            Assert.Equal(rig.Day(right), cycle.StartDate);
            foreach (var day in new[] { 30, 31 })
                Assert.Equal(("Menstrual", "Medium", cycle.Id), ((await rig.LogAsync(day))!.Phase,
                    (await rig.LogAsync(day))!.FlowIntensity, (await rig.LogAsync(day))!.CycleLogId));
            Assert.Equal(cycle.Id, Assert.Single(await rig.SymptomsAsync()).CycleLogId);
            Assert.Equal(expected, await rig.EstimatesAsync(right, 60));
            Assert.Equal("Menstrual", (await rig.Db.UserProfiles.AsNoTracking().SingleAsync(row => row.UserId == rig.UserId)).CurrentCyclePhase);
        });
    }

    [PostgresFact]
    public Task APhaseSheCorrectedStaysWhenANewStartSplitsItsCycle() => WithAccountAsync(async rig =>
    {
        await rig.StartAsync(1);
        await rig.FlowAsync(20, CyclePhaseDto.Ovulatory);
        await rig.StartAsync(15);
        Assert.Equal("Ovulatory", (await rig.LogAsync(20))!.Phase);
    });

    [PostgresFact]
    public Task ASymptomLoggedBeforeAnyStartIsKeptAndJoinsTheCycleThatLaterCoversIt() => WithAccountAsync(async rig =>
    {
        await rig.SymptomWithoutCycleAsync(3);
        await rig.SymptomWithoutCycleAsync(16);
        Assert.Empty(await rig.CyclesAsync());
        Assert.Equal(2, (await rig.OverviewAsync(16)).History.Symptoms.Count);
        Assert.False((await rig.EstimatesAsync(16, 16))[0].HasActiveCycle);

        await rig.StartAsync(15);
        var cycle = Assert.Single(await rig.CyclesAsync());
        var symptoms = await rig.SymptomsAsync();
        Assert.Equal(cycle.Id, symptoms.Single(row => row.Date == rig.Day(16)).CycleLogId);
        Assert.NotEqual(cycle.Id, symptoms.Single(row => row.Date == rig.Day(3)).CycleLogId);

        await rig.SymptomWithoutCycleAsync(17);
        Assert.Equal(cycle.Id, (await rig.SymptomsAsync()).Single(row => row.Date == rig.Day(17)).CycleLogId);
    });

    [PostgresFact]
    public Task AFlowLoggedWithoutACycleStartsNothingAndCanBeEditedAndCleared() => WithAccountAsync(async rig =>
    {
        await rig.BareFlowAsync(3, FlowIntensityDto.Light);
        await rig.BareFlowAsync(3, FlowIntensityDto.Heavy);

        var overview = await rig.OverviewAsync(3);
        Assert.Empty(overview.History.Cycles);
        Assert.Equal((false, 0, "Unknown"), (overview.Prediction.HasActiveCycle, overview.Prediction.CurrentDay, overview.Prediction.CurrentPhase));
        var log = Assert.Single(overview.PhaseLogs);
        Assert.Equal((null, "", false, "Heavy"), (log.CycleId, log.PhaseValue, log.IsKnownPhase, log.FlowIntensityValue));
        var today = await new PostgresDashboardOverviewStore(rig.Db, new PostgresNutritionTargetProjectionStore(rig.Db),
            TimeProvider.System).LoadOverviewAsync(rig.UserId, rig.Day(3), "UTC", CancellationToken.None);
        Assert.Equal(("Unknown", false), (today.CurrentPhase, today.HasActiveCycle));

        await rig.BareFlowAsync(3, FlowIntensityDto.None);
        Assert.Null(await rig.LogAsync(3));
    });

    [PostgresTheory]
    // A start before the flow day, on it and after it.
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    public async Task AFlowWithoutACycleAddsNoCycleWhenAStartIsLoggedLater(int start)
    {
        var expected = new List<CyclePredictionProjection>();
        await WithAccountAsync(async rig =>
        {
            await rig.StartAsync(start);
            expected = await rig.EstimatesAsync(start, 40);
        });
        await WithAccountAsync(async rig =>
        {
            await rig.BareFlowAsync(3, FlowIntensityDto.Light);
            await rig.StartAsync(start);

            var cycle = Assert.Single(await rig.CyclesAsync());
            Assert.Equal((rig.Day(start), (DateOnly?)null, 0), (cycle.StartDate, cycle.EndDate, cycle.CycleLength));
            var log = (await rig.LogAsync(3))!;
            Assert.Equal(start == 3 ? ("Menstrual", "Medium") : ("", "Light"), (log.Phase, log.FlowIntensity));
            Assert.Equal(expected, await rig.EstimatesAsync(start, 40));

            await rig.RemoveAsync(start);
            Assert.Empty((await rig.OverviewAsync(6)).History.Cycles);
            Assert.NotNull(await rig.LogAsync(3));
        });
    }

    [PostgresFact]
    public Task EditingAFlowWithoutAPhaseKeepsTheStoredPhase() => WithAccountAsync(async rig =>
    {
        await rig.StartAsync(1);
        await rig.BareFlowAsync(1, FlowIntensityDto.None);
        var log = (await rig.LogAsync(1))!;
        Assert.Equal(("Menstrual", "Period started", null), (log.Phase, log.Note, log.FlowIntensity));
    });

    [PostgresFact]
    public Task AnotherAccountCannotRemoveTheStart() => WithAccountAsync(async rig =>
    {
        await rig.StartAsync(1);
        var other = await rig.Store.RemoveStartAsync(Guid.NewGuid(), rig.Day(1), CancellationToken.None);
        Assert.Equal(SaveCyclePhaseLogOutcomeKind.Saved, other.Outcome);
        await SyntheticTenantSession.SetAsync(rig.Db, rig.UserId);
        Assert.Single(await rig.CyclesAsync());
        Assert.Equal("Period started", (await rig.LogAsync(1))!.Note);
    });

    [PostgresTheory]
    [InlineData(5, 4, 3, 2)]
    [InlineData(2, 3, 4, 5)]
    public async Task FiveOneDayCyclesAreRepairedOneByOne(params int[] order)
    {
        var expected = new List<CyclePredictionProjection>();
        await WithAccountAsync(async rig =>
        {
            await rig.StartAsync(1);
            expected = await rig.EstimatesAsync(1, 40);
        });
        await WithAccountAsync(async rig =>
        {
            for (var day = 1; day <= 5; day++) await rig.StartAsync(day);
            Assert.Equal(5, (await rig.CyclesAsync()).Count);
            foreach (var day in order) await rig.RemoveAsync(day);

            Assert.Single(await rig.CyclesAsync());
            Assert.Equal(expected, await rig.EstimatesAsync(1, 40));
            for (var day = 1; day <= 5; day++)
                Assert.Equal(("Menstrual", "Medium"), ((await rig.LogAsync(day))!.Phase, (await rig.LogAsync(day))!.FlowIntensity));
        });
    }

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
            Email = $"cycle-removal-{userId:N}@example.invalid",
            Username = $"cr_{userId.ToString("N")[..10]}",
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
            UpdatedAt = now
        });
        await db.SaveChangesAsync();
        try
        {
            await test(new Rig(db, userId, new PostgresCyclePhaseLogStore(db, new FixedClock(now))));
        }
        finally
        {
            db.ChangeTracker.Clear();
            await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(userId);
        }
    }

    private sealed record Rig(PostgresDbContext Db, Guid UserId, PostgresCyclePhaseLogStore Store)
    {
        private readonly CycleHistoryUseCase _history = new(new PostgresCycleHistoryStore(Db, TimeProvider.System));

        public DateOnly Day(int day) => First.AddDays(day - 1);

        public Task StartAsync(int day, FlowIntensityDto? flow = FlowIntensityDto.Medium) =>
            SaveAsync(day, CyclePhaseDto.Menstrual, flow, "Period started", true);

        public Task FlowAsync(int day, CyclePhaseDto phase) => SaveAsync(day, phase, FlowIntensityDto.Medium, null, false);

        public async Task BareFlowAsync(int day, FlowIntensityDto flow) =>
            await SaveAsync(day, CyclePhaseDto.Unknown, flow, null, false);

        public async Task RemoveAsync(int day) => Assert.Equal(SaveCyclePhaseLogOutcomeKind.Saved,
            (await Store.RemoveStartAsync(UserId, Day(day), CancellationToken.None)).Outcome);

        public async Task SymptomAsync(int day)
        {
            var cycle = (await CyclesAsync()).Last(row => row.StartDate <= Day(day));
            Assert.NotNull(await _history.SaveSymptomAsync(new SaveCycleSymptom(UserId, Guid.NewGuid(), cycle.Id, Day(day),
                "Cramps", 3, null)));
        }

        public async Task SymptomWithoutCycleAsync(int day) =>
            Assert.NotNull(await _history.SaveSymptomAsync(new SaveCycleSymptom(UserId, Guid.NewGuid(), null, Day(day),
                "Headache", 2, null)));

        public async Task<List<CyclePredictionProjection>> EstimatesAsync(int from, int through)
        {
            var days = new List<CyclePredictionProjection>();
            // The source only names whether the day itself has an entry, so it is not part of the estimate.
            for (var day = from; day <= through; day++)
                days.Add(await _history.ProjectPredictionAsync(UserId, Day(day)) with { PredictionSource = string.Empty });
            return days;
        }

        public Task<ServerCycleOverview> OverviewAsync(int today) =>
            new ServerCycleOverviewUseCase(_history, new PostgresCyclePhaseLogProjectionStore(Db))
                .LoadAsync(UserId, First.AddDays(-30), First.AddDays(90), Day(today));

        public async Task<List<CycleLogRecord>> CyclesAsync()
        {
            await SyntheticTenantSession.SetAsync(Db, UserId);
            return await Db.CycleLogs.AsNoTracking().Where(row => row.UserId == UserId).OrderBy(row => row.StartDate).ToListAsync();
        }

        public Task<List<SymptomLogRecord>> SymptomsAsync() =>
            Db.SymptomLogs.AsNoTracking().Where(row => row.UserId == UserId).ToListAsync();

        public Task<CyclePhaseLogRecord?> LogAsync(int day)
        {
            var date = Day(day);
            return Db.CyclePhaseLogs.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == UserId && row.LocalDate == date);
        }

        private async Task SaveAsync(int day, CyclePhaseDto phase, FlowIntensityDto? flow, string? note, bool start) =>
            Assert.Equal(SaveCyclePhaseLogOutcomeKind.Saved, (await Store.UpsertAsync(new SaveCyclePhaseLogInput(
                UserId.ToString(), Day(day), phase, flow, note, start), CancellationToken.None)).Outcome);
    }
}
