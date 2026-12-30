using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Infrastructure.PostgreSql.Dashboard;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Targets;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// The overview reads only the last 400 days of streak history and re-reads the full history only when a run reaches
/// that edge. These cases pin the counts on both sides of the edge, and a gap that must end a run inside the window,
/// so a change to the window cannot silently change the streak a user sees.
/// </summary>
public sealed class DashboardStreakWindowTests : IAsyncLifetime
{
    private const string Database = "mc_test_dashboard_streak_window";
    private static readonly DateOnly Today = new(2026, 12, 22);

    private string serverConnection = string.Empty;

    public async Task InitializeAsync()
    {
        if (!PostgresTestEnvironment.IsConfigured) return;
        var builder = new NpgsqlConnectionStringBuilder(
            PostgresTestEnvironment.RequireConnection(DisposableDatabaseFixture.EnvironmentVariable))
        { Database = "postgres", Pooling = false };
        Assert.Equal("127.0.0.1", builder.Host);
        serverConnection = builder.ConnectionString;
        await Execute(serverConnection, $"DROP DATABASE IF EXISTS {Database} WITH (FORCE)");
        await Execute(serverConnection, $"CREATE DATABASE {Database} TEMPLATE template0 ENCODING 'UTF8'");
        await using var context = Context();
        await PostgresSchemaMigrations.ApplyMigrationsAsync(context);
    }

    public async Task DisposeAsync()
    {
        if (!PostgresTestEnvironment.IsConfigured) return;
        await Execute(serverConnection, $"DROP DATABASE IF EXISTS {Database} WITH (FORCE)");
    }

    [PostgresFact]
    public async Task NutritionRunOfExactlyTheWindowSizeIsCountedInFull()
    {
        var user = await SeedUserAsync();
        await SeedNutritionDaysAsync(user, days: 400, skip: []);
        Assert.Equal(400, (await OverviewAsync(user)).NutritionStreakDays);
    }

    [PostgresFact]
    public async Task NutritionRunJustInsideTheWindowIsExact()
    {
        var user = await SeedUserAsync();
        await SeedNutritionDaysAsync(user, days: 399, skip: []);
        Assert.Equal(399, (await OverviewAsync(user)).NutritionStreakDays);
    }

    [PostgresFact]
    public async Task LongNutritionRunBeyondTheWindowIsCountedInFull()
    {
        var user = await SeedUserAsync();
        await SeedNutritionDaysAsync(user, days: 460, skip: []);
        Assert.Equal(460, (await OverviewAsync(user)).NutritionStreakDays);
    }

    [PostgresFact]
    public async Task NutritionGapInsideTheWindowEndsTheRunEvenWhenOlderDaysExist()
    {
        var user = await SeedUserAsync();
        // Days 0..9 back from today are logged, day 10 is a gap, and the older history is unbroken.
        await SeedNutritionDaysAsync(user, days: 460, skip: [10]);
        Assert.Equal(10, (await OverviewAsync(user)).NutritionStreakDays);
    }

    [PostgresFact]
    public async Task LongWorkoutRunBeyondTheWindowIsCountedInFull()
    {
        var user = await SeedUserAsync();
        await SeedWorkoutDaysAsync(user, days: 450, skip: []);
        Assert.Equal(450, (await OverviewAsync(user)).WorkoutStreakDays);
    }

    [PostgresFact]
    public async Task WorkoutGapInsideTheWindowEndsTheRunEvenWhenOlderDaysExist()
    {
        var user = await SeedUserAsync();
        await SeedWorkoutDaysAsync(user, days: 460, skip: [10]);
        Assert.Equal(10, (await OverviewAsync(user)).WorkoutStreakDays);
    }

    private PostgresDbContext Context() => new(new DbContextOptionsBuilder<PostgresDbContext>()
        .UseNpgsql(new NpgsqlConnectionStringBuilder(serverConnection) { Database = Database }.ConnectionString)
        .Options);

    private async Task<Guid> SeedUserAsync()
    {
        var userId = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(TestConnection());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO app.users (id, email, credential_type, created_at, updated_at,
                                   is_onboarding_complete)
            VALUES (@u, @email, 'password', now(), now(), true)
            """, connection);
        command.Parameters.AddWithValue("u", userId);
        command.Parameters.AddWithValue("email", $"streak-{userId:N}@example.test");
        await command.ExecuteNonQueryAsync();
        return userId;
    }

    /// <summary>Logs calories on each day back from today, except the offsets in <paramref name="skip" />.</summary>
    private async Task SeedNutritionDaysAsync(Guid userId, int days, int[] skip)
    {
        await using var connection = new NpgsqlConnection(TestConnection());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO app.daily_nutrition_logs (id, user_id, local_date, water_intake_ml, target_calories,
                target_protein, target_carbs, target_fat, total_calories, total_protein, total_carbs, total_fat,
                is_deleted, created_at, updated_at)
            SELECT gen_random_uuid(), @u, @today::date - g, 0, 2000, 150, 250, 70, 2000, 150, 250, 70,
                   false, now(), now()
            FROM generate_series(0, @days - 1) AS g
            WHERE NOT (g = ANY(@skip))
            """, connection);
        command.Parameters.AddWithValue("u", userId);
        command.Parameters.AddWithValue("today", Today);
        command.Parameters.AddWithValue("days", days);
        command.Parameters.AddWithValue("skip", skip);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>One completed session per day back from today (started at 18:00 UTC), except the skipped offsets.</summary>
    private async Task SeedWorkoutDaysAsync(Guid userId, int days, int[] skip)
    {
        await using var connection = new NpgsqlConnection(TestConnection());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO app.workout_session_logs (id, user_id, workout_name, started_at, completed_at,
                total_duration_seconds, total_volume_kg, is_deleted, created_at, updated_at,
                confirmed_active_seconds, timing_interval_confirmed_seconds)
            SELECT gen_random_uuid(), @u, 'Session',
                   ((@today::date - g)::timestamp + interval '18 hours') AT TIME ZONE 'UTC',
                   ((@today::date - g)::timestamp + interval '19 hours') AT TIME ZONE 'UTC',
                   3600, 1000, false, now(), now(), 0, 0
            FROM generate_series(0, @days - 1) AS g
            WHERE NOT (g = ANY(@skip))
            """, connection);
        command.Parameters.AddWithValue("u", userId);
        command.Parameters.AddWithValue("today", Today);
        command.Parameters.AddWithValue("days", days);
        command.Parameters.AddWithValue("skip", skip);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<DashboardOverviewResponse> OverviewAsync(Guid userId)
    {
        await using var context = Context();
        var store = new PostgresDashboardOverviewStore(context, new FixedTargets(), TimeProvider.System);
        return await store.LoadOverviewAsync(userId, Today, "UTC", CancellationToken.None);
    }

    private string TestConnection() =>
        new NpgsqlConnectionStringBuilder(serverConnection) { Database = Database }.ConnectionString;

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class FixedTargets : IServerNutritionTargetProjectionStore
    {
        public Task<ServerNutritionTargetProjection> LoadAsync(Guid userId, DateOnly date, CancellationToken cancellationToken) =>
            Task.FromResult(new ServerNutritionTargetProjection(2000f, 150f, 250f, 70f, "test", "test",
                null, null, null, null, null, false, false, CyclePhase.Unknown, "unknown", "available"));
    }
}
